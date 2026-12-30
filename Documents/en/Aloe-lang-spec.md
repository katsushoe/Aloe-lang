# Aloe Language Spec (Draft, English)

Draft - English + validity model (edit-version 257)

## Chapters

- [0. Overview](#ch0)
- [1. Basic Syntax](#ch1)
- [2. Type System](#ch2)
- [3. Numbers & Conversions](#ch3)
- [4. Blocks & Scope](#ch4)
- [5. Variables & Constants](#ch5)
- [6. Fields](#ch6)
- [7. Class / Struct / Interface / Trait](#ch7)
- [8. delete & invalid](#ch8)
- [9. is Operator](#ch9)
- [10. Collections](#ch10)
- [11. enum / bitfield enum](#ch11)
- [12. main Block](#ch12)
- [13. Standalone `_` is prohibited](#ch13)
- [14. swap Keyword](#ch14)
- [15. Operators](#ch15)
- [16. Exceptions](#ch16)
- [17. Modules / namespace / import](#ch17)
- [18. Pipes & Filters](#ch18)
- [19. Object / lock / Tick Runtime Model](#ch19)

## Key Section

- [4.2 with-blocks](#with-blocks)
- [4.2.1 with targets and evaluation](#with-targets)
- [4.2.2 Type-based with](#with-type)
- [4.3 Name resolution rules](#name-resolution)
- [8.1 Reference validity model](#validity-model)
- [2.4 boxing / unboxing](#boxing-unboxing)
- [2.5 Function types and lambdas](#function-types)
- [2.3.1 string as a value type](#string-value-semantics)
- [5.2.2 Implicit unbox cast](#implicit-unbox-cast)
- [18.2.1 Result\<T> and Error](#result-error-model)
- [18.2.2 Filter on error](#filter-on-error)
- [18.2.3 Failure pass-through](#result-pass-through)
- [15.4 |> operator](#pipe-forward-operator)
- [15.5 unbox operator](#unbox-operator)

> edit-version: 257\
> edit-date: 2026-12-30T05:00:36+09:00

> This document is an English draft based on the upstream specification.\
> In addition, it introduces a reference validity model using **delete / invalid** (chapter 8, decision 0116) and **removes null from the specification**.\
> It also includes an extension to **4.2 with-blocks**: **type-based with (for class/enum) as a shorthand for static members / enumerators**.\
> Furthermore, it introduces the universal type `object` and box objects, implicit unbox casts, and the `unbox` operator.\
> Other parts are kept as faithful as possible to the upstream.

---

<a id="ch0"></a>

## 0. Overview

Aloe is a statically typed scripting language aiming for simple and intuitive syntax.\
It runs on a stack-based virtual machine (AloeVM) and targets the following goals.

- Readable and writable for education and small applications
- Runs on the C# runtime and WebAssembly (WASM) environments
- Controls I/O and concurrency while remaining statically typed via `pipe` and `filter`

Features:

- Static typing
  - Type inference via `var`
  - Explicit typing via `let`
- Value types / reference types
  - `struct` ... value type
  - `class` / `object` ... reference type
- GC-based memory management (exact algorithm is VM-implementation-defined)
- Reference invalid state (`invalid`) as a language-level model
  - `delete` invalidates a reference variable; accessing members afterward throws an exception.
  - `invalid` is not assignable (for validity checks only).
- Universal reference type `object` and boxing / unboxing via box objects
- Dataflow-style design via `pipe` / `filter`

---

<a id="ch1"></a>

## 1. Basic Syntax

### 1.1 Comments

```
// single-line comment




/* multi-line
   comment */
```

```
struct Point { field x: int; field y: int; method sum(offset: int): int { return this.x + this.y + offset; } }
function measure(point: Point): int { return point.sum(1); }
```

- From `//` to end of line is a line comment.
- `/*` to `*/` is a block comment.
- Block comments are not nested: the comment starts at the first `/*` and ends at the first following `*/`.\
  Any additional `/*` or `*/` tokens inside are treated as part of the comment.

### 1.2 Identifiers

- Allowed characters: ASCII letters (A-Z, a-z), digits (0-9), underscore `_`
- The first character must be a letter or `_`.
- Identifiers are case-sensitive.
- Reserved words (1.3) cannot be used as identifiers.
- A standalone `_` is not a valid identifier. Underscores remain allowed inside identifiers such as `_name` and `foo_bar`.
- Characters outside ASCII (Japanese, accented letters, full-width letters and digits, emoji and so on) cannot be used in identifiers. They may appear only in comments, string literals and char literals; anywhere else they are a compile error (decision 0098).

### 1.3 Keywords

Reserved words. They cannot be names.

```
and  as  bitfield  break  catch  class  const  construct  continue
delete  else  enum  extends  extern  false  field  finally  function
guarded  if  implements  import  in  interface  is  let  lock  main
method  namespace  new  not  or  own  owners  private  protected
public  readonly  return  sealed  static  struct  super  switch  swap  task
this  throw  trait  true  try  var  void  while  with
```

Reserved words without syntax. They cannot be names.

```
abstract  async  case  do  for  null  throws  using
yield
```

Words with a meaning only in certain places. They can be names elsewhere. Do not use `unbox` and `invalid` as names: such a variable cannot be read.

```
default  drop  elseif  error  exception  filter  foreach  get  ifnot
internal  invalid  map  object  on  override  pipe  property  require
Result  set  unbox  virtual
```

- Use `namespace` (not `package`).
- `final` is removed; use `sealed` to prohibit extension.
- `instanceof` is removed; use `is` for type checks.
- `null` is removed from the specification.

### 1.4 Literals

- Integer literals: `10`, `0`, `-5`, `0x1A`, `0b1010`, etc.
- Floating point literals: `10.5`, `0.0`, `-3.14`
- Decimal literals: `10.12345678901234567890:d`
- Booleans: `true`, `false`
- Strings: `"Hello, World!"`
- Characters: `'A'`, `'z'`
- Escape sequences: strings accept `\\`, `\"`, `\n`, `\r` and `\t`; characters accept `\\`, `\'`, `\n`, `\r`, `\t` and `\0`. Any other escape sequence and a line break inside a string literal are compile errors (decision 0124). A string or character literal without its closing quote on the same line is reported where the literal starts ([decision 0132](../decisions/0132-trait-property-assignment-and-unclosed-literals.md)).
- Reference validity: `valid`, `invalid` (checks only; not assignable)
- Array literals: `[1, 2, 3]`
- List literals: `(1, 2, 3)`
- Set literals: `{1, 2, 3}`
- Map literals: `["key1": 10, "key2": 20]`
- Enum literals: `EnumType.Value1`
- Struct literals: `Point { x: 0, y: 1 }`
- Object creation: `new ClassName()`

### 1.5 Statement terminator

```
var x = 10;
x = x + 1;
print(x);
```

- All statements must end with a semicolon `;`.
- There is no automatic semicolon insertion.

### 1.5.1 Function completion

- A non-void function must return a value on every path that can complete normally.
- A literal `while (true)` loop with no reachable `break` cannot complete normally. A reachable `break` allows the loop to finish, so the function must still return a value on any path that continues afterward.
- For loop-exit analysis, a `break` in an unreachable branch is ignored. For example, a `break` inside `if (false)` does not make `while (true)` fall through.

### 1.6 Whitespace

> <a id="subtraction-tokenization"></a>Subtraction tokenization (2026-11-05): after a token that ends an operand, `-` is subtraction regardless of adjacent whitespace or comments: `n-1`, `n -1`, `n- 1` and `n - 1` are equivalent. This includes literal, call/getter, parenthesized and indexed left operands. In prefix positions a contiguous negative numeric literal remains one token, preserving minimum signed literals and negative float zero. Thus `n--1` subtracts negative one; no decrement operator is introduced. Existing literal ranges, checked arithmetic, precedence and runtime/bytecode contracts are unchanged. A wide positive integer literal is still parsed by the existing literal reader and retains existing runtime operand range checks.

- Spaces, tabs, and newlines separate tokens.
- Consecutive whitespace is treated as a single separator.
- Indentation has no semantic meaning.

### 1.7 Case sensitivity

- Identifiers and keywords are case-sensitive.
- All keywords are lowercase except `Result`.

---

<a id="ch2"></a>

## 2. Type System

### 2.1 Primitive types

Aloe defines the following 8 primitive types.

- `bool` / `boolean` - boolean value.
- `int` - signed integer. The range is int32 (-2147483648 to 2147483647); an integer literal outside it is a compile error.
- `float` - floating point number.
- `decimal` - high precision decimal number.
- `string` - string (internally Unicode).
- `byte` - unsigned integer 0-255.
- `char` - a single character.
- `void` - no return value (return-only type).

`valid` / `invalid` are not types. They are **special constants (literals) for checking reference validity**.\
`null` is removed from the specification; invalid references are modeled via `invalid`.

### 2.2 Composite / user-defined types

- Arrays: `T[]`
- Lists: `T()`
- Sets: `T{}`
- Maps: `map<T>` or `map<K/V>`
- `struct`
- `class`
- `enum`, `bitfield enum`
- Tasks: `task`
- Universal reference: `object`
- Pipes: `pipe<T>` (see Chapter 18)
- Result type: `Result<T>` (see Chapter 18)

### 2.3 Value types / reference types

- Value types:
  - `int`, `float`, `decimal`, `bool`, `byte`, `char`, `string`
  - `struct`
  - `enum`, `bitfield enum` (internal representation is int32)
  - `Result<T>` (see 18.2.1)
- Reference types:
  - `class`
  - `object`
  - `task`, `pipe<T>`, etc.

<a id="string-value-semantics"></a>

#### 2.3.1 Observable meaning of string as a value type (fixed)

- **An assignment is observed as a copy of the value.** An implementation may share the contents internally, but a program cannot observe it.
- **A string is immutable.** No operation changes the contents of an existing string. Concatenation and replacement return a new string.
- **The comparison operator `==` compares the contents**, not references.
- <a id="string-concatenation"></a>**The concatenation operator `+`** (decision 0077) concatenates only when both operands are `string` and returns a new string. An expression where only one operand is a string (such as `"n=" + 3`) is a compile error; there is no implicit string conversion. Direct WASM supports it (decision 0081).
- **The language has no operation that disposes of a value type.**
- Assigning a string to `object` always boxes it in a `String` box object (see 2.4).

#### object type

- `object` is a special reference type that can hold class, interface, trait, array, collection and function type values, and primitive values in a box object. A struct, an exception value, an enum, a `Result<T>` and a Task cannot be assigned to it; that is a compile error (decision 0118).
- Any reference-typed value can be implicitly assigned to `object` (reference copy).
- Assigning a primitive value to `object` performs boxing into the corresponding box object (see 2.4).
- There is no implicit conversion from `object` to a concrete type (use `as` or implicit unbox casts).
- The current compiler tracks local interface facts inside an if branch or while body. Positive `x is T` tests may be parenthesized and joined by `and`; `or` retains only facts guaranteed by every branch, joining targets to their unique most-specific common interface ancestor, including siblings and diamonds. Direct body assignments use the original declared type and clear temporary narrowing afterward; direct delete/consuming unbox also clear it. Earlier reads remain narrowed, while later reads require a fresh test or cast unless the declared type already provides the member. Nested if/else-if branches now preserve earlier and sibling reads. At a join, incoming facts survive only if every fallthrough path preserves them; writes on non-rejoining return, rethrow and proven non-fallthrough paths do not invalidate the surviving path. Single-pass with blocks preserve incoming facts until writes; captured class/named-box targets remain independent of the original local. Synchronous try/catch preserves facts until writes, discards facts for possibly written slots at catch entry, and merges only fallthrough outcomes. A direct top-level local declaration initializer or assignment to an already declared local whose right-hand side, optionally wrapped in parentheses, is a (possibly parenthesized) signed integer literal divided or remaindered by an (optionally parenthesized) integer literal zero is treated as a guaranteed exceptional edge; later statements are unreachable and do not affect catch-entry facts. If only one try/catch path falls through, facts from that path continue; if both fall through, only facts common to both are retained. While/foreach entry now discards incoming facts for locals possibly written in the header/body. Earlier reads outside the loop remain narrowed; while conditions may re-establish body facts each iteration, including nested conditional/with/try writes. Negation flips the selected truth branch, and an explicit else block uses facts guaranteed when its condition is false. Outer false-branch facts apply to else-if conditions and branches, with separate branch states and write invalidation at their joins. An if/else joins both continuing branches through a unique most-specific common interface, or exports the final facts of its sole continuing branch, while a no-else exit guard applies guaranteed positive false-condition facts; ambiguous/no-common-ancestor joins and interface intersections remain unsupported.

#### Struct restrictions and copying

- Struct fields may only be primitives and other structs.
- Reference-typed fields (e.g., classes) are not allowed.
- Struct assignment always copies by value.
- No max-size limit is defined by the spec.

#### Class vs struct

- A class may have struct fields.
- Assigning a class instance to another variable copies the reference (the object is shared).

<a id="boxing-unboxing"></a>

### 2.4 boxing / unboxing (box objects and ToXxx)

> <a id="boxing-subset"></a>Boxing/nonconsuming-unboxing prototype (2026-10-13): int, byte, char, float, decimal, string and bool/boolean values box when assigned/passed/returned to generic object, used in typed object[] elements/writes, or explicitly cast as object. Each boxing allocates a fresh heap identity; existing reference assignment shares its handle. Inferred primitive arrays retain their primitive element type. A matching live box can be extracted using as P or an expected primitive assignment/argument/return/array-element/index context, including a primitive cast fallback. Extraction preserves the primitive payload and does not consume or mutate the box reference. Wrong kinds, dead references, bad box shape/payload or numeric conversion fail with InvalidCastException; ifnot remains lazy. No API changes the value of a box. Existing array/class/queue roots retain boxes through GC. String payloads remain managed immutable strings, with no heap Object edges. Runtime names box:int, box:string and corresponding canonical primitive names are reserved one-field descriptors; raw callers must supply valid shape/kind/domain and descriptors are not authenticity protection. Enum/struct/pipe values do not box. Named box types/constructors/ToXxx are described below; Operator/condition unboxing is described in section 5.2.2; direct WASM support was added later ([decision 0091](#wasm-values)). See [the boxing decision](../decisions/0005-primitive-boxing.md). This example executes after AloeBC round-trip.

> <a id="named-box-subset"></a>Named box prototype (2026-10-13): builtin reference types Integer, Byte, Char, Float, Decimal, String and Boolean support exactly one corresponding primitive constructor argument and zero-argument ToInt/ToByte/ToChar/ToFloat/ToDecimal/ToString/ToBool extraction. Construction allocates a fresh existing box; matching primitive assignments/parameters/returns box automatically and reference aliases preserve identity. Generic object references require as Integer etc to recover the named type. Primitive-to-named-box casts box the original kind then check it; incompatible kinds throw InvalidCastException or evaluate ifnot lazily, without numeric conversion. Extraction validates a live one-field matching box and preserves its primitive payload without consuming the reference. All seven type names are reserved for class/enum/struct declarations; rename conflicting user-defined types. Inheriting boxes, private payload properties/setters and other ToXxx members are unsupported. Named box arrays support literals, empty contexts, indexing/writes/Length/foreach and nested jagged arrays with existing GC/Tick rules. They are invariant and use exact runtime descriptors box:int[], box:string[] etc, with one [] per level. Named Byte reference contexts require a byte value; use new Byte(255) for the existing byte constructor literal context. No new syscall/opcode/codec format is added. Operator/condition unboxing is described in section 5.2.2; direct WASM support was added later ([decision 0091](#wasm-values)). See [the named-box decision](../decisions/0006-named-box-types.md). This example executes after AloeBC round-trip.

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

> <a id="box-with-subset"></a>Named-box with prototype (2026-10-13): with accepts expressions statically typed as Integer, Byte, Char, Float, Decimal, String or Boolean, including constructors, function/property results, indexed elements and explicit named casts. Each target is evaluated once from left to right and retained in a rooted temporary local. Its matching zero-argument .ToXxx() can be used in value expressions; extraction is nonconsuming and preserves the exact primitive kind and existing live-reference/box-shape/payload checks. Reassigning or deleting the original variable does not change the captured target. Multiple targets can mix boxes with existing class/enum/struct targets; duplicate member candidates within one block are ambiguous, while inner blocks take priority and restore the outer context on exit. No bare ToXxx shorthand is added. Private payloads, setters, ignored extraction results, bare box type targets and statically opaque object targets are rejected. Cast an opaque object to its named box type first. Invalid captured references fail with InvalidReferenceException when a member is read; an unused invalid target alone does not dereference it. Tick/getter extraction and GC use existing rules; no new syscall, opcode or codec layout is introduced. Operator/condition unboxing is described in section 5.2.2; direct WASM supports it since [decision 0106](../decisions/0106-wasm-object-with-and-unimplemented-calls.md). See [the box-with decision](../decisions/0009-named-box-with.md). This example returns 42 after AloeBC round-trip.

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

Aloe defines a **box object** class for each primitive type in order to store primitives inside `object`. A box object name starts with an uppercase letter and derives from `object`.

- `bool` / `boolean` - `Boolean`
- `int` - `Integer`
- `float` - `Float`
- `decimal` - `Decimal`
- `string` - `String`
- `byte` - `Byte`
- `char` - `Char`

#### 2.4.0 Canonical boxing rules (fixed)

- **Assigning a primitive value (including a string) to `object` always boxes it in the corresponding box object.**
- Assigning a box object to `object` keeps its reference; it is not boxed again.
- A box object stores the corresponding value internally, but it does not expose a public value property (value is private).
- Unboxing is performed via the corresponding `ToXxx()` method.
- Canonical `ToXxx()` names are:
  - `ToBool()`, `ToInt()`, `ToFloat()`, `ToDecimal()`, `ToString()`, `ToByte()`, `ToChar()`
- Unboxing: extracting a primitive from `object` uses `as`, implicit unbox casts, or the `unbox` operator.

#### 2.4.1 No conversion

- **No type conversion is performed.** `as` and implicit unbox casts do not convert between numeric types or parse strings; these cases fail.

<a id="parse"></a>

#### 2.4.2 Parse (from a string to a number)

`as` does not convert strings to numbers. The box objects have a static method **`Parse`** for that ([decision 0120](../decisions/0120-standard-exceptions-and-parse.md)): `Integer.Parse` (int), `Byte.Parse` (byte), `Float.Parse` (float) and `Decimal.Parse` (decimal).

- The argument is a `string`. Spaces (U+0020) and tabs (U+0009) at both ends are ignored; other white space is not. White space inside the text and digit separators are not accepted, nor are `NaN` and `Infinity`.
- A string that does not have the format raises `FormatException`. A string that has the format but a value outside the range raises `OverflowException`. The format is checked first.
- Integer and Byte: `[+|-]?[0-9]+`, `[+|-]?0x[0-9a-fA-F]+` or `[+|-]?0b[0-1]+`. The prefixes are lowercase. Byte accepts no sign. The ranges are -2147483648..2147483647 and 0..255.
- Float: `[+|-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)`, and optionally `[e|E][+|-]?[0-9]+`. The result is the nearest float, ties to even. A value above the largest float, and a nonzero value that would round to zero, raise `OverflowException`.
- Decimal: the same form without an exponent. Trailing zeros are kept (`"1.50"` gives `1.50`). Digits beyond 28 decimal places or a 96-bit integer are rounded, ties to even. A value outside the range, and a nonzero value that would round to zero, raise `OverflowException`.
- A statement that only calls `Parse` and ignores the result is a compile error. There is no `TryParse` (decision 0118); use `try / catch`.

<a id="function-types"></a>

### 2.5 Function types and lambdas

```
function twice(x: int): int { return x * 2; }
function makeAdder(k: int): (int) -> int { return (x: int) => x + k; }

let f: (int) -> int = twice;               // a function name is a value
let square: (int) -> int = (x: int) => x * x;
let hello: () -> void = () => print("hello");
let pick: (string, int) -> string = (s: string, n: int): string => { if (n > 1) { return s + "s"; } return s; };
print(f(21));                               // 42
```

- A function type is `(T1, T2) -> R`; `() -> R` takes nothing and `-> void` returns nothing. Types match structurally and exactly: the parameter and result types must be the same (no variance).
- A top-level function name written without a call is a function value. A lambda is `(x: T, ...): R => expression` or `=> { statements }`. Parameter types are required; `: R` may be left out only when the lambda is assigned, passed or returned to a function type. A void lambda with an expression body must be a call.
- A lambda captures the outer locals and parameters it uses **by value**, when the lambda is made; later changes of the outer variable are not seen, and assigning a captured variable, or a field or property of a captured struct, inside the lambda is a compile error; so are `delete` and `unbox` of a captured variable. Copy the value to a new variable to change it. `this` cannot be used inside a lambda: name it first (`let self = this;`). The body of a lambda does not inherit an enclosing lock (19.18). A captured reference that is already invalid when the lambda is made stays invalid; using it inside the lambda fails with `InvalidReferenceException`, as a direct read does (decision 0099).
- A function value is called as `f(a)` (local or parameter) or `x.f(a)` / `this.f(a)` (class field; reading another object's field follows the lock rules of chapter 19). Calling an invalid function value raises VmException. Function values cannot be compared with `==`/`!=` except with `invalid`.
- Function types may be locals, parameters, results and class fields. Arrays, Lists, Sets, Maps, struct fields, pipe elements and Task fields of function types are compile errors. Direct WASM supports function types, function values, lambdas and guarded function types with the same results (decision 0094 part 3); since decision 0097 (item 4, 2026-12-19) this includes lambdas that capture a List, Set or Map and function types with such parameters or results. Calling an invalid function value traps there.
- In the VM a function value is a heap object of type `<function>` (field 0: function index; other fields: captured values), called by the syscall `FunctionValueCall` (88). See [decision 0094](../decisions/0094-function-types-and-lambdas.md).

---

<a id="ch3"></a>

## 3. Numbers & Conversions

### 3.1 int and float

- Expressions mixing `int` and `float` result in `float`.
  - `int + float -> float`
  - `int - float -> float`
  - `int * float -> float`
  - `int / float -> float`

### 3.2 decimal

- `decimal` is a high-precision decimal number.
- Mixed expressions with `int` promote to `decimal`. Mixing `decimal` and `float` is a compile error because no implicit precision policy is defined.
- The current compiler subset supports decimal `+`, `-`, `*`, `/`, `%`, and numeric comparisons. Mixing with `int` keeps a `decimal` result.
- Overflow / underflow / precision issues are treated as `OverflowException`.

### 3.3 enum and int

- Aloe does not have a parenthesized cast syntax (e.g., `(T)x`).
- Type conversions are performed via the `as` operator (see 15.1). Numeric values change type only through `to_int`, `to_float`, `to_byte`, `to_char` and `to_decimal` (decision 0080, standard library 4.3).
- Implicit and explicit conversions between enum and int are prohibited.
- Mixing enum and numeric types in an expression is a compile error (except bit ops on bitfield enum).
- Internal representation of enum / bitfield enum is int32.

### 3.4 byte and char

- `byte`:
  - Range is 0-255.
  - Arithmetic between bytes is allowed, but out-of-range may be an error.
  - Mixed expressions with int promote to int.
- `char`:
  - Arithmetic on char is not allowed.
  - Comparisons (`==`, `<`, `>`, etc.) are only allowed between chars.
  - No implicit conversion to/from numeric types.

### 3.5 NaN / Infinity

- Numeric overflow/underflow are handled as exceptions, not NaN/Infinity.
- `ZeroDivisionException` is thrown for division or modulo by 0 / 0.0.
- The modulo operator accepts `int`, `float`, and `decimal` operands. `int`/`float` pairs promote to `float` when either operand is `float`; `decimal`/`int` pairs promote to `decimal`.

---

<a id="ch4"></a>

## 4. Blocks & Scope

Blocks are delimited by `{` and `}`, and each block introduces a new scope.

- `main` block
- Class definition block
- Method definition block
- A standalone `{ ... }` block wherever a statement can stand (decision 0119)

### 4.1 Static (lexical) scope and shadowing

```
class Sample {
    field value: int = 1;
    method foo(): void {
        var value = 2;        // shadows the field
        print(value);         // 2
        print(this.value);    // 1
    }
}
```

- Aloe uses static (lexical) scoping.
- Declaring the same name in an inner scope shadows the outer one.
- If a field name conflicts with a local variable, the local wins; use `this.` to access the field.

<a id="with-blocks"></a>

### 4.2 with-blocks (member access shorthand)

Aloe provides `with` blocks to write repeated member accesses more concisely.

```
with (user) {
    .name = "Alice";
    .age = .age + 1;
    print(.name);
}
```

- Inside `with (expr) { ... }`:
  - `.Member` is shorthand for `(expr).Member`.
  - `expr` is evaluated exactly once at the start of the block and stored (not re-evaluated).
- **`_` is not special.** There is no implicit variable for the with-target.
- Nested `with` blocks:
  - `.Member` is searched from the innermost `with` outward (see 4.3.3).
  - Outer objects also remain accessible via their variable names.
- A `with` can list several targets, separated by commas in one pair of parentheses: `with (a, b) { ... }`. If two of them have the member, `.Member` is a **compile error**; write `a.Member`. The form `with (a), (b)` does not exist ([decision 0127](../decisions/0127-bare-call-lookup-and-with-targets.md)).

> <a id="with-properties-and-interfaces"></a>Properties and interfaces in with blocks ([decision 0108](../decisions/0108-with-properties-and-interfaces.md), 2026-12-23): when the target is an object, `.Name = value;` calls the setter of the property `Name`, as `target.Name = value;` does: the reference is checked first, then the value is evaluated once. A getter-only property is a compile error. If a field and a property have the same name, code of the class that declares the field, and an `own` block that may assign the field, assigns the field. The target can also be a value of an interface or trait type; the block can then use the methods and properties of that type, and the call runs the implementation of the object's class. An invalid reference throws `InvalidReferenceException` when a member is used. A value of type `object` still needs a cast; arrays, Lists, Sets and Maps as targets, and assignment into a struct inside an object (`.p.x = value;`), are still compile errors. The VM and direct WASM give the same results.

`with` is syntactic sugar: it can be desugared into explicit `obj.member` accesses before type-checking and codegen.

<a id="with-targets"></a>

#### 4.2.1 with targets and evaluation (the target is evaluated once and kept)

The target of `with (target)` is an expression. It is **evaluated once at the start of the block and kept**.\
`.Member` in the block expands to a member access on the kept target.

##### 4.2.1.1 Number of evaluations (fixed)

- The target expression is evaluated only once.
- The result is kept internally and used throughout the block.
- No syntax evaluates the target expression again.

##### 4.2.1.2 Types of the target (no primitives or containers; structs and references of a known type)

- **A primitive type (bool/int/float/decimal/string/byte/char/void) cannot be a target.**
- **A struct can be a target if it is a local variable or a parameter.** A struct in a field, a property, an array element or a function result is a compile error. For a field of a nested struct, use the outer variable as the target and write `.a.x` (decision 0127).
- **An array, List, Set or Map cannot be a target (decision 0118).**
- **A value of a class, interface or trait type, and a box object such as `Integer`, can be a target.** A value of type `object` cannot, because its members are not known.

> Primitives have no properties or methods, so they are excluded as targets of `with`. A struct has members, so it is included.

##### 4.2.1.3 Evaluation order of a member chain (left to right)

If the target is a chain such as `a.b.c`, `with` evaluates it from **left to right**.\
The result is one kept target value.

- Each step is evaluated only once.
- The result of the chain must be a reference (see 4.2.1.2 for structs).

##### 4.2.1.4 No locking, timeout or special exception handling (fixed)

- `with` does not pin or lock the target.
- `timeout(...)` is not part of the `with` syntax.
- `with` has no `catch` of its own; use an ordinary `try/catch`.

<a id="with-type"></a>

#### 4.2.2 Type-based with (static / enumerator shorthand)

In addition to `with (expr)`, Aloe supports `with` targeting a **type name**.

```
with (TypeName) {
    .SomeStaticMethod();
    .SomeStaticProperty = 1;
}
```

Here `TypeName` must be one of:

- a `class` type
- an `enum` / `bitfield enum` type

A struct has no static members (decision 0118). Static properties (decision 0119), static methods and enumerators can be used. A static field cannot be used from outside its class (see 7.1.2), and so not as `.Name` either. Assigning a static property without a setter is a compile error.

In this case, it is interpreted as a “type-context with”:

- The content inside `()` is not evaluated as a runtime value.
  - The compiler resolves `TypeName` as a type; it does not instantiate anything.
- Inside the block:
  - `.Member` is shorthand for `TypeName.Member`.
  - Accessing instance members inside a type-based with is a compile error.

<a id="name-resolution"></a>

### 4.3 Name resolution rules (ambiguity is a compile error)

In Aloe an ambiguous name is a compile error. The search order below is fixed. This section applies to identifiers (unqualified names) and type names.

#### 4.3.1 Search order of an unqualified identifier (x)

1. Local variables and parameters of the current block (from the innermost scope outward)
2. In a class, struct, trait or Task: static fields and methods of the same type. Instance methods include inherited ones
3. Top-level declarations in the same namespace (functions, types and so on)
4. Names introduced by `import` (see 17.2 for the order)

<!-- -->

- Instance fields are not searched. Write `this.name`.
- Methods are searched only for the calls `name(...)` and `value |> name`. A name written as a function value (see 2.5) does not mean a method.
- A call `h()` that means an instance method of a class acts like `this.h()`. For a `virtual` method, the `override` of the runtime class runs ([decision 0128](../decisions/0128-bare-calls-act-like-this-calls.md)).
- If the name of a call means an instance method in static code, a field initializer or a lambda, it is a **compile error**, because there is no `this`. A function of the same name is not called instead.
- Static methods of a base class are not searched.
- In a method of a trait, the methods that the trait declares, includes or requires come first, then functions. A method that only the class has comes after them.
- A method or function that the program declares is called instead of a built-in of the same name for the numeric conversions such as `to_int`, `exit`, `set_error_handler` and `clear_error_handler` ([decision 0127](../decisions/0127-bare-call-lookup-and-with-targets.md)).
- Parent namespaces are not searched.
- Several candidates at the same step are a **compile error**.
- If a type name and a value name (such as a variable name) are the same and the syntax cannot tell them apart, it is a **compile error**.

#### 4.3.2 Member lookup (obj.Member)

- `obj.Member` is resolved from the static type of `obj`.
- With inheritance, the search goes from the derived type to its base types.
- Declaring two or more methods with the same name in one type is a **compile error** (there is no overloading; this also applies to functions, constructors, and between static and instance methods; see 7.3).
- Members can be chained after any value: a field, a property, a call or an element. The last member of a statement can be called or assigned, as in `this.list.Add(x);`, `this.items[0].Name = v;` and `make().run();`. Everything before the last member is evaluated once, from left to right ([decision 0130](../decisions/0130-member-chains.md)).
- `this.p.x = v;`, where `p` is a struct field, changes only `x` of the field. The value is evaluated first; then `p` is read, changed and written back. The rules for writing the field `p` apply (`readonly`, `guarded`, `own`).
- Assigning a member of a struct that a property, method or function returns is a **compile error**, because the struct is a copy.

#### 4.3.3 .Member in a with block

- `.Member` is searched from the innermost `with` outward, and the first member found is used (see 4.2).
- If several targets of the same `with (a, b)` have the member, it is a **compile error**.

---

<a id="ch5"></a>

## 5. Variables & Constants

### 5.1 var (type inference)

```
var i = 10;
var f = 10.5;
var s = "Hello";
var c = 'A';
var b = 255;
var arr = [1, 2, 3];
var lst = (1, 2, 3);
var st  = {1, 2, 3};
var mp  = ["key": 10];
var fb  = new FizzBuzz();
```

- The variable type is inferred from the right-hand expression.
- `var x = 1;` is always `int`.
- `var x = 1.0;` is treated as `float`.
- `var x = invalid;` is a compile error (`invalid` is not assignable).
- If the RHS expression is of type `object`, the inferred type is `object`.

```
function SomeFunc(): object {
    return 123;   // boxing to Integer
}




function main(args: string[]): int {
    var x = 1;            // int
    var a = 123;          // int
    var v = SomeFunc();   // object
    return 0;
}
```

### 5.2 let (explicit type)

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

- `let x: Foo = invalid;` is a compile error (`invalid` is not assignable).
- Variables declared with `var` or `let`, parameters and `foreach` variables can be assigned again. Assigning to a `foreach` variable changes neither the collection nor the next iteration. Use `const` for a name that must not be assigned again (decision 0124).

### 5.2.1 Uninitialized references

Declarations of reference-typed variables may omit initialization. The form is `var x: T;`; `let` and value types always need an initializer. In that case, the reference is treated as **invalid** (uninitialized and invalid are not distinguished).

```
var obj: Foo;        // OK (uninitialized reference)
obj.Value;           // runtime exception (InvalidReferenceException)
```

- An uninitialized reference-typed variable is treated as **invalid** at runtime.
- Member access on an invalid reference throws **InvalidReferenceException**.

<a id="implicit-unbox-cast"></a>

### 5.2.2 Implicit unbox cast (non-consuming)

> <a id="operator-unboxing-subset"></a>Operator/condition implicit-unboxing prototype (2026-10-14): arithmetic, ordering and primitive/reference comparisons extract matching boxes without consuming or changing aliases. Named box operands supply their own primitive kind; opaque references use the peer primitive/named-box kind or a fixed numeric expected result type. Two opaque numeric operands without that context are rejected; use explicit as casts. Integer-only masks/shifts/complement provide an int context for opaque references, while named Byte and other non-int kinds remain rejected there. Native byte/int/float/decimal arithmetic promotion applies after exact extraction; extraction performs no conversion or parsing, and decimal/float mixing remains rejected. if/while, not and/or provide a bool context. Expressions evaluate once from left to right; failed left extraction prevents right-side effects and short-circuiting skips the unselected right expression and cast. Two reference operands of ==/!=, including named boxes, retain ObjectId identity comparison; a primitive/reference pair extracts for scalar comparison. Comparisons with invalid remain validity checks. Invalid or incompatible boxes throw the existing implicit-as InvalidCastException and preserve the source reference. Existing array/class/function/GC roots and Tick/getter reads apply. String/char/bool operands support only their existing native comparisons/logical operations; no string concatenation or numeric parsing is added. No new syscall/opcode/codec layout; dynamic runtime kind inference remains unsupported, and direct WASM boxes were added later ([decision 0091](#wasm-values)). See [the operator-unboxing decision](../decisions/0010-operator-condition-unboxing.md). This example returns 42 after AloeBC round-trip.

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

In contexts where the **expected type** is fixed to a primitive type `P`, an **implicit unbox cast** is permitted for expression `E`. An implicit unbox cast **does not consume** the reference (it does not invalidate a variable).

Examples of contexts where implicit unbox casts are permitted:

- `let x:P = E;` (initialization)
- `x = E;` (assignment, where `x` has type `P`)
- `return E;` (function return type is `P`)
- `f(E)` (parameter type is `P`)

Implicit unbox casts are semantically equivalent to `E as P`, and throw `InvalidCastException` on failure. Using an alternate value via `ifnot` is available only with an explicit `as` (see 15.1).

Success conditions (no conversion is performed):

- The runtime value of `E` is the primitive `P`.
- Or the runtime value of `E` is the corresponding box object (e.g., `Integer`) and `P` can be extracted via `ToXxx()`.

Prohibited:

- No numeric type conversion (e.g., do not implicitly convert `Integer` to `byte`).
- No parsing or format conversion (e.g., do not implicitly convert `"123"` to `int`).

```
let o: object = 123;      // boxing: Integer
let i: int = o;           // OK (implicit unbox cast) == (o as int)




let s2: string = o;       // failure (no conversion) throws InvalidCastException
```

### 5.2.3 Recommendation (as / implicit unbox)

- To handle a failure with a branch, use `as P ifnot ...`.
- An implicit unbox cast is shorter, but a failure throws an exception.

### 5.3 Constants (const)

```
const MaxCount: int = 100;
const Pi: float = 3.14159;
const AppName: string = "Aloe VM";
```

- `const` variables are not reassignable.
- `const` requires a type annotation.
- A top-level `const` (decision 0121) has the type `int`, `bool`, `byte`, `char`, `float`, `decimal` or `string`. Its initializer is limited to expressions known at compile time: literals, other top-level `const` values, standard constants known at compile time, and operators on them. The rules of the calculation are those of the run time; overflow and division by zero are compile errors.
- Top-level `const` values can refer to each other in any order and across files. A cycle is a compile error.
- Visibility and name resolution are those of functions (`import`, qualified names, `internal`; chapter 17). The name must differ from the functions and types of the namespace. A local variable or parameter hides a `const` of the same name.
- A top-level `const` behaves like the literal of its value at the place of use: an `int` const from 0 to 255 can be assigned to a `byte` variable, and conditions and `map` expressions of pipelines accept it.

> <a id="local-scalar-const-subset"></a>Local scalar const subset (2026-11-04): `const name: T = expression;` requires a type annotation and initializer for int, bool/boolean, byte, char, float, decimal or string. The initializer runs once whenever execution reaches the declaration, with ordinary typed-let conversions, range checks and exceptions; compile-time evaluation is not required. Values can be read/copied normally. Direct assignment and either operand of `swap` are rejected, including `swap(name,name)`. Nested lexical bindings are distinct; a shadow initializer reads the outer binding. Nominal, reference, collection and pipe constants are outside this subset. Direct WASM supports its existing int/bool/byte/char/float kinds; string is supported by decision 0081 and decimal by [decision 0091](#wasm-decimal). No deep immutability, new opcode or syscall is introduced. See [decision0041](../decisions/0041-local-scalar-const.md).

---

<a id="ch6"></a>

## 6. Fields

Fields in class/struct are declared with the `field` keyword.

```
class Sample {
    private field count: int = 0;
    readonly field id: int;




    construct(id: int) {
        this.id = id;
    }
}
```

- `field` ... normal field.
- `readonly field` ... assignable only inside the constructor; read-only afterward.
- A field without an initializer must be initialized by the constructor. In a class, every path on which the constructor returns normally must have assigned each field of a value, pipe or function type; otherwise it is a compile error (decision 0115). Assignments only inside a loop body do not count. When the constructor uses a method or setter of the same class, the fields these assign count as assigned. An unassigned reference field is an invalid reference.
- **A class variable member cannot be public.** A `public field` is a compile error.
- A class member variable is private state owned by the Object itself and cannot be read or written directly by another Object.
- State exposed outside the class is provided through a `public property`.
- Structs are value types; the Object ownership rules in this specification apply to class instances.

> <a id="readonly-scalar-class-field-subset"></a>Readonly scalar class fields (2026-11-04): `readonly field name: T;` supports int, bool/boolean, byte, char, float, decimal and string instance fields. Assign only through `this.name = expression;` inside the constructor of the class declaring that field. Repeated constructor assignment is allowed. Methods, constructor helpers, getters, derived constructors writing inherited fields, and `with` writes are rejected. Reads retain existing visibility/getter rules. Reference/collection/pipe, enum, struct and static readonly fields, and readonly on methods/properties/constructors remain unsupported. Field initializers were unsupported in this increment (added by decision 0075, see below); this increment adds no class definite-assignment requirement, deep immutability or runtime freezing. Previously readonly was accepted but not retained; writes are now checked. See [decision0042](../decisions/0042-readonly-scalar-class-fields.md).

> <a id="readonly-class-field-types"></a>Adopted0048 readonly class fields (2026-11-10): existing enum, struct and non-pipe heap-reference field types join the seven scalar types. Only this.field in its declaring constructor may replace, delete or consume-unbox the readonly binding; repeated constructor assignments remain allowed. Methods, getters, setters, derived constructors and with blocks cannot replace or invalidate that binding. A copied reference is an ordinary alias: deleting/unboxing that local alias does not clear the field. Objects and collection contents reached through the reference remain mutable. A copied struct retains value semantics and cannot modify the stored snapshot. No new class nested-struct assignment grammar, field initializer, initialization/non-null guarantee, struct readonly field, static state, pipe support or direct WASM is introduced. Existing runtime/GC/opcode behavior is unchanged. See decision0048.

> <a id="field-initializers"></a>Field initializers and readonly struct fields (decision 0075, 2026-12-01):

```
class Settings {
    field retries: int = 3;
    readonly field name: string = "default";
    construct(name: string) { this.name = name; }   // initializers run first
}
struct Point {
    readonly field x: int = 0;
    field y: int = 0;
}
var p = Point { y: 2 };   // x comes from its initializer
```

- `field name: Type = expression;` is allowed on class and struct instance fields, readonly fields included.
- Class: the initializers run in declaration order before each constructor body. With inheritance, each type from the root runs its initializers and then its constructor (`super`: 7.3). A class without a constructor runs them at `new`; `new C()` then needs every field of the class, and of each base class without a constructor, to have an initializer.
- Struct: the initializers run in declaration order before the constructor body, and those fields count as initialized. A struct literal may omit fields that have initializers; the omitted fields' initializers run after the literal's written values, in declaration order, and the initializers of written fields do not run. `new S()` on a struct without a constructor needs an initializer on every field.
- An initializer cannot use `this`, instance members or constructor parameters. A class initializer is static code of its class and may use that class's static fields directly.
- A readonly field with an initializer may be assigned again through `this.x` in its constructor.
- Pipe fields, Task fields and exception fields cannot have initializers.
- `readonly field` on a struct: only `this.x` inside that struct's constructor may assign it. Any other assignment is a compile error: through a local, a `with` block, an array element, or a nested path that passes through or ends at a readonly field (including `this.a.b` in a constructor, which writes a copied value). Initializers and struct literals initialize the field and are allowed.
- Readonly pipe fields stay rejected (decision 0048): consuming a pipe changes its state, so it cannot be a readonly binding.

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

- Class is a reference type.
- `sealed class` cannot be extended via `extends`.
- Only single inheritance is supported.
- Mutable State is owned by an Object, and only that Object may modify its member variables.
- Another Object reads state through a `public property` and requests state changes through a `public method`, which runs at the call site (decision 0088).

> <a id="async-removed-status"></a>Decision 0088 step 5b (2026-12-08): `async`, the CallBuffer, Tick Quiescence and the three `on error` forms (class, `static on error` and Task `on error`, plus `CallBuffer.onError`) are removed. Writing `async` on a method, or one of the `on error` forms, is a compile error that says to remove it; `async` stays a reserved word. Every method runs at the call site, as in C#, and an exception propagates to the caller. Dated implementation notes in this specification that mention async calls, queued arguments or async boundaries describe the model before this step; read them as ordinary synchronous calls.

#### 7.1.1 public property (instance)

- A `public property` is a synchronous Query for reading the state of an Object instance from another Object.
- A class instance public property may define a synchronous scalar setter after its getter (decision0047). External assignment such as `player.HP = 100;` requires that setter; getter-only properties remain read-only.
- A getter reads the current state; a write is visible at once (decision 0088).
- Code of the class reads its own and inherited properties as `this.Name`. If a field and a property have the same name, `this.Name` means the field ([decision 0131](../decisions/0131-read-own-properties-through-this.md)).
- A getter follows the same rules as a method: it may write fields, array elements, Lists, Sets and Maps, consume references with `delete` and `unbox`, and call functions that do (decision 0124). Writing getters that do not change visible state is recommended.

#### 7.1.2 public static property

- A `public static property` belongs to a type's static context, not to any Object instance.
- In `TypeName.Property`, `TypeName` is resolved as a type / static namespace and is not evaluated as an Object Reference.
- A public static property may define both a getter and a setter. Assignment `TypeName.Property = value;` invokes the setter synchronously.
- A static property setter runs at the call site, like a public static method.
- Inside a setter accessor, the assigned value is available through the implicit name `value`.

**Static state (decision 0069).** The static state of a type is the state of the type as one Object and follows the same rules as Object fields.

- Declaration: `static field name: Type = initializer;` and `static readonly field name: Type = initializer;`. An initializer is required. Static fields cannot be `public` and Tasks cannot declare them. They currently hold `int`, `bool`, `byte`, `char`, `float`, `decimal`, `string` and enum values.
- Initialization: before the first statement of `main`, every type's static fields are initialized once, in declaration order. A `static readonly field` cannot be assigned after its initializer.
- Owner: only the type's own static methods and static property accessors use its static fields directly. Other code, including the type's instance methods, uses public static properties and public static methods; `TypeName.field` is a compile error.
- Visibility (decision 0088 step 5c): a write to a static field is visible at once to every reader, including a static property getter called from other code. A failed Tick keeps what was written.
- Concurrency: during a Tick, static methods and static property accessors of one type that has static state run one at a time. Different types may run in parallel.
- Top-level global variables are not provided; only `const` is allowed at the top level.

```
class Display {
    static field windowMode: bool = false;
    public static property WindowMode: bool { get { return windowMode; } set { windowMode = value; } }
    public static method toggle(): void { windowMode = not windowMode; }
}

Display.WindowMode = true;     // in main: visible at once
Display.toggle();              // runs at the call site (decision 0088)
```

#### 7.1.3 public / private / protected instance methods

- Public, private and protected instance methods all run at the call site, as in C#, and may return values (decision 0088). A public method can be called from another Object.
- Parameter and result types follow the same rules for every visibility (objects, arrays, enums and structs included).
- Recursion, including mutual recursion between public methods, is allowed as in C#.
- An exception thrown by a method propagates to the caller and can be caught with `try` / `catch`.
- `async` was removed by decision 0088. Writing it is a compile error; it stays a reserved word for a possible future meaning.

#### 7.1.4 static methods

- Static methods run at the call site and may return values (decision 0088). Their parameter and result types follow the instance method rules.

**extern static methods (decision 0085).** `extern static method name(parameters): Type;` declares a static method whose body is implemented by the embedding host in .NET. `extern` is a reserved word.

- An extern static method is public and synchronous; callers use it like any static method (`Input.isDown(Key.F11)`). It has no body and ends with `;`. A class may mix ordinary and extern static methods.
- `extern` on instance methods, properties and fields, and together with private, protected, virtual, override or guarded, is a compile error. Tasks cannot declare extern methods.
- Parameters and results are `int`, `float`, `bool`, `string` and enum values, and the result may be `void`. Enum values are passed to .NET as integers or as a .NET enum.
- The implementation is bound by the namespace-qualified name of the class and the method (`neon.Input.isDown`; `Clock.now` without a namespace). The host registers implementations when it creates the VM. When the VM loads a module, every extern method the program calls must be registered with a matching signature; otherwise the VM is not created and the error lists every missing or mismatched name. Extern methods nothing calls need no implementation.
- The call runs synchronously at the call site (decision 0067). An exception thrown by the implementation becomes `HostException`, whose Message is "<.NET exception type>: \<message>", and can be caught by `try` / `catch`. Whether an implementation may be called concurrently is a property of the implementation.
- In direct WASM, an extern method is a host import (decision 0086, [the host import note](#wasm-host-imports)).

```
namespace neon;
enum Key { Left, Right, F11 }
class Input {
    extern static method isDown(key: Key): bool;
    extern static method mouseX(): float;
}
```

#### 7.1.5 constructor

- The recommended model is: `new` executes the constructor synchronously, fully initializes the Object, then returns its Object Reference to the caller.
- A constructor may call methods of other Objects; those calls run at the call site (decision 0088).
- A constructor may pass `this` to functions and methods. A `virtual` method called from a constructor runs the implementation of the class being created (decision 0124).
- Until a field is assigned, a reference field is an invalid reference. Reading a value-type field before it is assigned is a program error and fails at run time; whether `catch` can catch that failure is not specified (decision 0124).

### 7.2 struct

> <a id="struct-catch-initialization"></a>Constructor exception flow (2026-10-20): each reachable catch starts from the fields definitely initialized before try. Fields assigned only on a normal try path cannot be read as initialized inside a handler. After try/catch, a field counts as initialized only when every continuing reachable path initializes it. Proven unreachable catches do not establish initialization; noncontinuing paths do not weaken the continuing join.

> <a id="struct-subset"></a>Current basic struct implementation (2026-10-12): struct/sealed struct and field declarations, literals such as `Point { x: 1, y: 2 }`, local field reads/writes (including nested paths), and value copies through assignments, function arguments/returns, class fields and method arguments are supported. Field types are int, byte, char, float, decimal, bool, normal/bitfield enums and other structs. Enum identity is checked by the compiler in literals, field writes, constructors, method arguments/returns and getters; integers and other enum types cannot be substituted. At runtime enum fields retain the existing signed-int32 integer representation, so no VM opcode or AloeBC format change is required. Every field is initialized exactly once; expressions evaluate once in written order. Empty structs and forward struct type references are allowed; reference fields and recursive layouts are rejected. Int fields are checked against int32 limits. Storage uses immutable snapshots without reference fields, rebuilding the containing path when a field changes. This preserves value-copy semantics and avoids missed copies at mutable storage boundaries, so immutable snapshots are used instead of boundary-specific mutable deep copies. Synchronous construct(...) and new Type(...) are supported. Constructors initialize every field through sequential this.field assignments, may declare locals and call functions, and may read previously initialized fields (including nested fields). Reassignment is allowed. Parameters currently support the same primitive/struct value types as fields. Arguments evaluate once from left to right and retain independent value copies. Missing initialization, uninitialized reads, duplicate constructors/parameters, and wrong argument counts/types are rejected. Constructor if/else, while and foreach flow is supported with definite-initialization checks. At a branch join only fields initialized on every path count as initialized. while/foreach paths may execute zero times, so field writes inside their bodies do not count after the loop unless the field was initialized before entry. Reads before assignment are rejected. Constructors allow early `return;` only after every field is initialized on that path. Nested assignments such as `this.field.path = expression` are supported after the containing field has been assigned a complete struct value; immutable values are rebuilt along the path. Assigning through an uninitialized containing field and returning an expression are rejected. An empty struct without a constructor accepts new Empty(); structs with fields require a constructor or a complete literal. Constructor bodies lower to ordinary synchronous functions returning a freshly assembled immutable value, preserving the existing VM and AloeBC formats. A with block targeting one or more struct locals supports field reads and writes, including nested paths. It also supports synchronous `.method(...)` calls and getter-only `.Property` reads. Methods returning void are used as statements; non-void results must be consumed. In value expressions, struct-valued results and nested fields support further field, property and non-void method access. Calls and getters read the current target-local value, including preceding field writes, and arguments evaluate once from left to right. Member lookup searches the innermost block first; duplicate names in the same block are errors even when member kinds differ. Property writes need a property with a setter (decision 0107). Assignment rebuilds the immutable snapshot and stores it back into the target local, leaving other value copies unchanged. Targets must be struct locals; other expressions and temporary values are rejected, as are with blocks inside struct constructors. Synchronous struct methods are declared as `method name(parameters): Type` and called as `value.method(...)` on a struct local, or as `this.method(...)`/`method(...)` inside a method. Parameters and non-void returns support int, byte, char, float, decimal, bool, normal/bitfield enums and structs; methods may also return void. Methods can read `this.field` and nested fields. Since struct receivers are passed by value, methods are read-only; assignments to `this` or its fields are rejected. Getter-only public struct properties are declared as `public property Name: Type { get { ... } }`. Property access on a struct local, `this`, or a struct-valued property result invokes the synchronous getter; getters may return primitive, enum or struct values, and returned structs retain value-copy semantics. Inheritance and layout annotations remain unsupported. Setters and comparisons are described below (decision 0107). Direct WASM supports structs since decision 0091. The constructor, with, method and property examples below are supported by the current compiler.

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

> <a id="struct-setters-and-equality"></a>Struct property setters and comparison ([decision 0107](../decisions/0107-struct-setters-and-equality.md), 2026-12-22): a struct property may add `set { ... }` after `get { ... }`. The setter reads the new value from `value`, may assign `this.field`, nested fields and other properties with a setter, and may end early with `return;`. An assignment such as `p.X = value;`, `p.inner.X = value;` or `.X = value;` in a `with` block changes only that variable; copies keep their values. When the setter throws, the variable keeps its previous value. Readonly fields cannot be assigned in a setter, a struct constructor cannot assign the struct's own properties, and `p.Property.field = value;` is rejected because the property returns a copy. `==` and `!=` compare two values of the same struct type field by field with each field's own `==`, including nested structs. Both sides are evaluated once from left to right. Other comparison operators, different struct types, exceptions, `Error` and `Result` are rejected. Direct WASM gives the same results.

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

- Struct is a value type.
- Fields are limited to primitives and other structs (reference-typed fields are prohibited).
- Struct copying is always by value.
- Struct inheritance is not supported (`sealed struct` is only a “no extension” marker).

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

`super(arguments);` calls the constructor of the base class (decision 0122).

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

- `super(arguments);` can be written only as the first statement of the constructor of a derived class. It is required when the base constructor has parameters. Otherwise it may be left out, and the base constructor is called without arguments.
- A derived class without a constructor, or without `super(arguments);`, is a compile error when the base constructor has parameters.
- The arguments cannot use `this` or instance members. They can use the constructor parameters, functions and static members.
- Order: the arguments of `super`, the initializers and the constructor of the base class, the field initializers of this class, the remaining statements of the constructor.
- `super` cannot call methods or properties of the base class.

Order of type declarations ([decision 0129](../decisions/0129-types-in-any-declaration-order.md)):

- A class, interface, trait or exception may be declared after its use. This holds for `extends`, `implements`, `with`, exception bases, fields, parameters and results. Two classes may use each other as field types.
- A cycle through `extends`, `implements`, `with` or exception bases is a compile error.
- Static fields are still initialized in declaration order, also when the base type is declared later (see 7.1).

Members with the same name (decision 0124):

- There is no overloading. One scope cannot declare two functions with the same name, a class has at most one constructor, and a class cannot declare a static and an instance method with the same name.
- A derived class can declare an instance method with the name of a base class method only to `override` a `virtual` method. The name of a `private` method of the base class cannot be used either.
- A derived class can declare a static method with the name of a static method of the base class. It cannot declare a field or a property with the name of one in the base class.
- `virtual` and `override` are only for `public` instance methods. An `override` method can be overridden again in a further derived class. An `override` method cannot call the implementation of the base class.

### 7.4 interface

> <a id="interface-catch-shadowing"></a>Ordered typed catch flow (2026-10-20): a later handler is unreachable when an earlier catch type is assignable from its type, including repeated types and a catch-all after catch(Exception). The compiler keeps parsing and type checking the later handler, while excluding its writes, consumers, return/break/continue edges and constructor initialization from continuing flow joins. The same rule applies to nested-handler write scans and loop-transfer classification. A broader later type or a sibling type remains conservative and reachable; this rule does not infer the exact exception raised by an arbitrary try body. Runtime catch ordering and emitted handler tables are unchanged.

> <a id="interface-decimal-initializer-flow"></a>Decimal constant initializers (2026-11-03): explicit decimal let declarations and inferred var declarations may prove +, -, \*, / over decimal literals and parentheses nonthrowing, or distinguish the first zero-division/overflow exception. Decimal underflow in multiplication/division is also overflow, matching VM arithmetic. Signed literals keep their ordinary parsing rules. A fully recognized nonthrowing constant expression may supply a decimal type to lexical shadow analysis; variable arithmetic, mixed types and assignments remain conservative. No decimal value propagation is added.

> <a id="interface-decimal-assignment-flow"></a>Existing decimal local/parameter assignments (2026-11-03): a complete decimal-literal expression using parentheses and +, -, \*, / is independently nonthrowing only when the shared VM-value arithmetic evaluator returns normal completion. This safe assignment proof uses the lexical target type, including branch/loop shadows. Unknown or object targets, variable arithmetic, mixed types, member/index writes and potentially throwing expressions remain conservative. This does not extend the typed exceptional-outcome or nested handled-failure proofs to decimal assignment; runtime, bytecode and value propagation are unchanged.

> <a id="interface-decimal-constant-comparison-flow"></a>Decimal constant comparison operands (2026-11-03): the existing nonthrowing comparison proof also accepts a completely recognized decimal-literal +, -, \*, / expression on either side when shared VM-value arithmetic proves normal completion. Existing int/byte promotion rules remain; float/decimal and char/numeric pairs stay outside the proof. Conditions, explicit/inferred boolean initializers and boolean assignments reuse this proof. Both boolean outcomes remain possible: comparison truth is not constant-folded, and no branch write is pruned. Zero division, overflow/underflow, unknown operands, calls, unboxing and variable arithmetic remain conservative. Runtime, bytecode and value propagation are unchanged.

> <a id="interface-decimal-handled-assignment-flow"></a>Handled decimal assignment failure (2026-11-03): a nested try containing exactly one assignment to an existing lexical decimal local or parameter may be proven nonthrowing outward when a fully recognized decimal-literal expression fails before the store and its first matching typed/default catch is independently nonthrowing. Preserve zero-division versus overflow/underflow and first-failure order. The target keeps its previous value. Unmatched or rethrown failures, throwing/reference-writing handlers, unknown/object targets, variable arithmetic and extra statements remain conservative. This extends the single-statement handled-failure proof only; general decimal-assignment exception-outcome analysis, runtime and bytecode are unchanged.

> <a id="interface-nonthrowing-float-literal-expression-flow"></a>Nonthrowing float literal expressions (2026-11-03): complete float-literal expressions with parentheses, signed literal tokens and +, -, \*, / may supply a float type only when shared AloeValue arithmetic proves normal completion. This preserves the VM float32 rounding and its overflow/underflow and zero-division behavior. Explicit/inferred initialization, existing float local/parameter assignment, comparison operands and speculative lexical types reuse the proof. Infer before binding; retain object/unknown/foreach shadow masks and scope restoration. Comparison truth is not folded. Throwing expressions, variable arithmetic, mixed arithmetic types, calls, unboxing and unsupported syntax remain conservative. Float typed exceptional outcomes and nested handled-failure proofs are not extended; runtime, bytecode and value propagation are unchanged.

> <a id="interface-literal-float-first-failure-flow"></a>Float literal first-failure flow (2026-11-03): explicit float and inferred var initializers consisting entirely of recognized float-literal arithmetic retain normal completion or their first ZeroDivisionException/OverflowException, including float32 underflow and signed zero. Existing typed handler ordering and rethrow joins apply. A nested try containing exactly one int/decimal/float declaration or an assignment to an existing lexical numeric local/parameter may prove no outward exception when its guaranteed failure precedes the store and the first matching catch is independently nonthrowing. This extends the previous float exclusion only. Unknown/variable/mixed expressions, object targets, unmatched/rethrown failures, throwing/reference-writing handlers and extra statements stay conservative. General float assignment/return exception-outcome analysis, comparison truth folding, runtime and bytecode are unchanged.

> <a id="interface-exact-typed-numeric-return-flow"></a>Numeric return expression flow (2026-11-03): return operands of float/decimal functions may retain normal completion or the first zero-division/overflow (including underflow) when a complete literal expression of the corresponding numeric kind is recognized. The return destination gates this classification; existing int/bool expression analysis is retained. Independently proven normal int/bool/float/decimal returns exclude unreachable catch writes. A single guaranteed failing primitive return can also be proven handled by its first matching independently nonthrowing catch. Unmatched/rethrown failures and throwing handlers remain conservative. When no try/catch path continues, restore entry type facts only for checking unreachable statements; do not create a live continuation. Live continuation joins are unchanged. Unknown reads/arithmetic/calls, unboxing and object-return boxing remain conservative; byte literals and incompatible return types retain ordinary validation. An empty arithmetic failure set alone is still not a general nonthrowing proof. No numeric conversion, value propagation, runtime or bytecode contract is changed.

> <a id="interface-arithmetic-catch-flow"></a>Constant arithmetic catch flow (2026-10-22): constant-int local assignments can distinguish guaranteed zero division from checked int32 overflow and exclude incompatible typed catches from continuing interface-flow joins. Statically selected `if`/`else if`/`else` branches continue to following statements when their supported bodies complete normally; statically false loops are skipped, and a statically true loop does not imply that later statements are reachable. Condition comparisons retain exact failure types only when left-to-right evaluation and short circuiting prove them; an unknown earlier operand prevents inferring a later operand's exception type. Nonthrowing bool local/parameter conditions, boolean combinations and bool `==`/`!=` comparisons may join branches with equal supported arithmetic outcomes, including normal completion followed by a later exact failure. The same nonthrowing bool analysis recognizes while conditions masked to false or true. Supported branches and normally continuing paths retain the union of possible zero-division and overflow exceptions, including a nonthrowing bool loop that may run zero times. A typed catch is excluded only when none of those exceptions can reach it after earlier handlers. Unknown calls, unsupported conditions and control transfers retain conservative catch reachability. Handlers remain subject to type checking. See decision 0017 for the bounded analysis contract.

> <a id="interface-arithmetic-return-flow"></a>Arithmetic return flow (2026-10-22): within the supported finite exception analysis, bare return and successful constant-int arithmetic return expressions end the current function path. A return operand that provably fails retains its exact zero-division or checked-overflow exception instead. Earlier possible arithmetic exceptions remain in the union. Arithmetic operands retain left-to-right evaluation order; unknown calls or other unsupported return expressions keep catch reachability conservative. This does not infer that a function is nonthrowing or change runtime return/exception behavior.

> <a id="interface-arithmetic-loop-transfer-flow"></a>Arithmetic loop-transfer flow (2026-10-22): supported finite exception paths distinguish break and continue. The nearest while consumes its own transfers; an inner break does not exit an outer loop. Break permits following statements after that loop, while continue returns to its condition. A nonthrowing condition that may be false retains the zero-iteration or later-condition exit. An always-true loop with no break does not make following statements reachable. Exact arithmetic exceptions from earlier or alternative paths remain in the union. Unknown operations and unsupported constructs retain conservative catch reachability.

> <a id="interface-speculative-shadow-types"></a>Speculative loop and nested-handler scans mask unparsed local and foreach bindings instead of borrowing an outer variable type. Unknown shadow types cannot prove an unboxing or comparison nonthrowing. Ordinary lexical parsing still uses the actual local type.

> <a id="interface-scalar-literal-read-flow"></a>A single char, float or decimal literal, optionally parenthesized, is also a nonthrowing direct constant read after ordinary compile-time literal validation. This supports matching typed/inferred initializers, assignments and supported primitive comparisons. Malformed or out-of-range literals still fail compilation; float/decimal mixing remains forbidden. This does not prove arithmetic, casts, unboxing or unary operations nonthrowing.

> <a id="interface-inferred-primitive-initializer-flow"></a>An inferred var initializer is independently nonthrowing only for direct primitive local/parameter reads, string literals, proven safe int32 constant arithmetic or independently nonthrowing boolean expressions. Its inferred primitive type is bound after the initializer and remains scoped to its branch or loop, including shadow initializers reading the outer binding. Reference inference, calls, casts, member/index reads and unknown arithmetic remain conservative. Ordinary type inference and runtime behavior are unchanged.

> <a id="interface-handled-constant-nested-flow"></a>A nested try containing exactly one explicitly typed int local declaration, an inferred int var declaration, or one assignment to an existing int local/parameter, with constant arithmetic that definitely raises ZeroDivisionException or OverflowException, can be proven not to throw outward when its first matching catch body is independently proven nonthrowing. The failing expression does not write its target. Unmatched failures, rethrow, throwing handlers, variable arithmetic, member/index assignments, other target types and additional statements remain conservative. This proof preserves ordinary type checking and runtime behavior.

> <a id="interface-arithmetic-rethrow-flow"></a>Arithmetic rethrow flow (2026-10-23): bare throw retains the active caught zero-division/overflow family. Exact arithmetic catch types constrain the family even after an unknown original call; base-type and catch-all handlers require a finite proven candidate set, excluding failures already handled by earlier clauses. Nested handlers replace the active context, including unknown contexts, and restore the enclosing context on exit. Supported branches, loops and nested try bodies retain it. Reachable unknown operations before rethrow invalidate the finite proof. This changes only bounded interface analysis; general nonthrowing inference is unchanged. The VM retains the active exception until dispatch and restores the selected try's enclosing catch depth, so an inner try may handle rethrow and resume in the same outer catch. Break and continue end only catch contexts exited on the way to their target loop; catch contexts enclosing that loop remain active.

> <a id="interface-optional-boolean-flow"></a>Optional boolean exception outcomes (2026-10-24): bounded analysis separately tracks normal false/true values and finite zero-division/checked-overflow failures. Short-circuit and/or, unary not and boolean equality/inequality preserve evaluation order; only reachable normal left outcomes evaluate the right operand. A failing left operand skips an unknown right call. These outcomes compose through supported declarations, local assignments, returns, if and while conditions, retaining earlier possible failures. Reachable unknown calls or unsupported operations invalidate the finite proof. There is no local value correlation, interprocedural inference or runtime change; an empty failure set is not a separate general nonthrowing proof.

> <a id="interface-int-comparison-flow"></a>Nonthrowing int comparisons (2026-10-24): comparisons using <, <=, >, >=, == or != between typed int local/parameter reads and independently proven successful constant-int arithmetic have no language exception edge. Parenthesized operands are supported. The analysis retains both possible boolean values without correlating local values; it composes with existing boolean/finite-exception analysis for supported declarations, assignments, branches and loops. Variable arithmetic, calls, indexing, member access and other types remain outside this new proof. Reachable unknown operations and potentially taken writes still invalidate interface facts. There is no runtime or bytecode change.

> <a id="interface-scalar-comparison-flow"></a>Same-type scalar comparison flow (2026-10-25): direct byte, char or float local/parameter reads compared with another read of the same type add no language exception edge for <, <=, >, >=, == and !=. Operand parentheses are allowed. This extends the bounded int comparison proof without inferring the result or correlating repeated values. Calls, variable arithmetic, member/index reads and mixed-type comparisons remain outside this additional proof; reachable writes still invalidate interface facts. Existing VM comparison semantics are unchanged.

> <a id="interface-decimal-comparison-flow"></a>Decimal comparison flow (2026-10-26): the same nonthrowing proof also covers direct decimal local/parameter reads compared with reads of the same type using all six comparison operators. Decimal min/max comparisons do not introduce checked-arithmetic overflow. Decimal arithmetic, calls, member/index reads and mixed-type comparisons remain outside this proof; no runtime or value-correlation semantics change.

> <a id="interface-mixed-numeric-comparison-flow"></a>Compatible mixed numeric comparison flow (2026-10-26): direct typed reads, and already-proven constant int operands, may compare int/byte with int/byte/float/decimal in either order without an exception edge. This extends the same-type restriction above; all six operators are covered, without value correlation. Float/decimal mixing and ordered char/numeric mixing are not added. Variable arithmetic, calls, member/index reads remain conservative. Runtime conversions and comparison results are unchanged.

> <a id="interface-string-equality-flow"></a>String equality flow (2026-10-26): direct typed string local/parameter reads compared with == or != also have no exception edge. This follows existing ordinal equality semantics without changing comparison results. Ordered string comparison is not added. Calls, member/index reads and value correlations are not newly inferred. Raw VM tests include empty strings, Unicode/surrogate values and null equality; this does not add null source syntax.

> <a id="interface-string-literal-equality-flow"></a>String literal equality flow (2026-10-26): direct string literal operands, including parentheses and either operand order, now join typed string reads in the nonthrowing ==/!= proof. They use existing constant loads and ordinal equality without runtime allocation or casts. Optional arithmetic failures still compose through boolean operators. Calls, checked casts, reference writes and ordered string comparisons are not newly proven. Normal literal parsing/type checks, comparison results, bytecode and runtime behavior are unchanged.

> <a id="interface-nonthrowing-while-flow"></a>Independent nonthrowing while flow (2026-10-26): a while contributes no catch edge only when its condition is independently nonthrowing and every reachable body operation belongs to the same bounded safe subset. False-only conditions skip the body. Nested while bodies consume their own bare break/continue; following statements are still checked for exceptions. Calls, variable arithmetic and return operands remain conservative; unreachable handlers remain type checked. This does not prove termination or change runtime/bytecode behavior.

> <a id="interface-reference-alias-flow"></a>Reference alias flow refinement (2026-11-04): known non-pipe reference kinds are distinct from unknown speculative shadows. Direct reference reads may initialize inferred var aliases or typed let aliases with a single-token object/class/interface/named-box annotation; alias chains and same-kind handle returns add no allocation or unboxing edge. Initializers read the outer binding before a new shadow is bound, and ordinary nominal assignability remains checked. A copy after an earlier boxing allocation does not repeat that allocation; this does not prove the earlier allocation safe. Primitive boxing, calls, constructors, casts, fields/indexes, pipe aliases, multi-token typed reference annotations and unknown bindings remain conservative. This extends the preceding direct-reference return note without completing general CFG analysis or changing runtime/bytecode.

> <a id="interface-reference-copy-flow"></a>Reference copy flow refinement (2026-11-05): typed let aliases use the existing complete type grammar, including array/set/list suffixes and map annotations. A direct non-pipe reference initializer or assignment copies its existing handle without allocation, unboxing or dereference; invalid handles can therefore be copied too. Parentheses and alias chains preserve this proof. Initializers resolve before new lexical bindings, unknown shadows remain unknown, and ordinary nominal/collection assignability checks still apply. Scalar boxing, calls, construction, casts, fields/indexes and pipe reads remain outside the proof. Live writes to an interface receiver still invalidate its narrowing. This is partial general CFG precision, not a new exception/runtime/bytecode contract.

> <a id="interface-struct-scalar-field-flow"></a>Struct scalar-field flow (2026-11-05): direct reads from already parsed, source-typed struct locals/parameters, including nested struct field chains and whole-expression parentheses, join the existing nonthrowing scalar read proof. The final field must be int/bool/byte/char/float/decimal/string. This supports scalar initializers, returns and existing comparisons without allocation or heap dereference. Nominal fields are checked against declared struct shapes; properties/methods, calls, constructors, indexing, enum/struct results and speculative shadows remain conservative. Class getters are not treated as fields. Ordinary field/type/initialization checks and runtime guards remain unchanged; this does not complete general reference/field/index CFG analysis.

> <a id="interface-reference-equality-flow"></a>Reference equality flow (2026-11-05): == and != between direct, non-pipe heap-reference locals/parameters, including whole-operand parentheses and nonthrowing reference aliases, are analyzed as nonthrowing handle comparisons. Existing boolean initialization, return, short-circuit and branch analysis can use this proof. It does not infer that two references are equal, inspect their objects or remove ordinary type checks. Calls, allocation, indexing, casts, unboxing, pipes and unknown speculative shadows retain their possible exceptions. General reference/field/index CFG precision remains incomplete.

> <a id="interface-reference-validity-flow"></a>Reference validity comparison flow (2026-11-05): the existing bare invalid sentinel on either side of ==/!= with a direct non-pipe heap-reference local/parameter joins the nonthrowing handle-comparison proof. Both live and deleted parameter values are supported without reading heap contents. The compiler does not infer reference liveness or a constant comparison result. Executable operands, casts, indexing, unknown shadows and reachable failures remain conservative; scalar/pipe comparisons and unsupported sentinel placements still fail ordinary parsing.

> <a id="interface-enum-return-flow"></a>Enum return flow (2026-11-05): direct reads of enum locals/parameters and declared enum fields of already parsed source-typed structs, including nested struct fields, now join the nonthrowing same-kind return proof. Inferred aliases initialized from those direct reads retain the enum kind in lexical flow analysis. Ordinary parsing still validates the exact nominal enum type; this does not enable enum/int conversions, enum comparisons in the exception proof, calls, properties, indexing, allocation or unknown shadows. The earlier scalar-field scope is extended only for enum reads and returns; bytecode/runtime and general CFG completion are unchanged.

> <a id="scalar-class-property-setters"></a>Adopted0047 scalar class property setters (2026-11-05): a public instance property may declare get { ... } followed by set { ... } for int/bool/byte/char/float/decimal/string. The setter receives the implicit typed value parameter and returns void. local.Property = expression; and this.Property = expression; check receiver validity, evaluate the value once and invoke the setter synchronously with ordinary assignment typing. Inherited setters use their declaring implementation; overriding is not added. Existing this.Field precedence is preserved when field/property names coincide. Readonly fields remain writable only directly in their declaring constructor, including when a constructor calls a setter. Existing try/catch/finally and exception propagation apply; completed writes are not rolled back, and setter calls stay possibly throwing for interface flow. Getter-only writes, setter-only/reordered/duplicate accessors, async/static/virtual/override properties, non-scalar setters and compound assignments remain unsupported (struct setters: decision 0107); direct WASM runs setters with the VM's results (decision 0097). See decision0047.

> <a id="interface-enum-binding-flow"></a>Enum binding flow (2026-11-05): typed let declarations and direct local assignments from enum locals/parameters or declared struct enum fields join the nonthrowing enum read/return proof. Lexical aliases and shadows retain enum kinds, while ordinary parsing still validates nominal enum identity. Calls, indexing, conversions, unknown shadows and reachable failures retain exceptional paths. Enum const declarations and enum comparison proof are not added; runtime and bytecode are unchanged.

> <a id="interface-direct-reference-return-flow"></a>Direct reference return refinement (2026-11-04): for a non-pipe reference return type, a single already parsed reference local/parameter, optionally wrapped in balanced parentheses, can be proven nonthrowing. Returning its handle does not allocate, unbox, dereference or perform a runtime cast; ordinary nominal assignability remains required. An invalid handle can also be returned without dereference. Unparsed declarations and shadows, primitive boxing/unboxing, constructors, function calls, fields, indexes, casts and pipe returns remain conservative. This adds no runtime, syscall or bytecode behavior and does not complete general reference/field/index CFG analysis.

> <a id="interface-nonthrowing-branch-flow"></a>Independent nonthrowing branch flow (2026-10-26): if/else/else-if contributes no catch edge only when each reachable condition and selected body has an independent bounded nonthrowing proof. Constant and short-circuit outcomes may skip bodies or later else-if conditions. Nested branches and proven while bodies compose. Following statements remain checked conservatively; no common transfer, termination, value correlation or interprocedural contract is inferred. Reachable calls, variable arithmetic, reference writes and return operands remain conservative. Unselected branches and handlers are still type checked; runtime/bytecode are unchanged.

> <a id="interface-scoped-primitive-proof"></a>Scoped primitive nonthrowing proof (2026-10-26): the independent proof tracks supported int/bool/string let declarations by lexical scope, binding a name after its initializer. Each branch, while body or nested block has a separate type overlay; shadowed names do not replace outer bindings. String initialization is proven only for direct typed string reads or literal constants, with parentheses allowed. Calls, casts, implicit unboxing, concatenation and writes are not newly proven. This is not constant propagation or an extension of the separate finite arithmetic exception classifier. Normal type checks and runtime/bytecode behavior are unchanged.

> <a id="interface-nested-try-proof"></a>Nested try (2026-10-28): the outer nonthrowing proof may skip nested handlers only when their try body is independently proven nonthrowing. Unknown or potentially throwing nested bodies remain conservative. Ordinary type checks and runtime/bytecode behavior are unchanged.

> <a id="interface-primitive-assignment-proof"></a>Same-type primitive local assignment (2026-10-27): the independent nonthrowing proof accepts assignments to int, bool, string, byte, char, float or decimal locals and parameters when the right side is a direct same-type read or a string literal for a string target or a proven nonthrowing boolean expression for a bool target or a proven nonthrowing constant int expression for an int target (parentheses allowed). Lexical scope remains in effect. Potentially throwing calls, casts, implicit unboxing, conversions, arithmetic, member and index writes remain conservative; runtime, bytecode and ordinary type checks are unchanged.

> <a id="interface-scalar-read-initializer-proof"></a>Typed scalar read initialization (2026-10-27): the independent nonthrowing proof accepts direct same-type byte, char, float and decimal local or parameter reads in let initializers, including parentheses and scoped bindings. Calls, arithmetic, casts, conversions and object unboxing are not newly proven. Normal type checks and runtime/bytecode remain unchanged.

> <a id="interface-int-read-initializer-proof"></a>Typed int read initialization (2026-10-27): the independent nonthrowing proof now accepts int let initializers that directly read an int local or parameter, with parentheses and supported lexical bindings. This extends the constant-only initializer rule above. It adds no conversions, arithmetic value propagation or general exception contract. Variable arithmetic, calls, casts and implicit unboxing remain conservative. The separate finite arithmetic exception classifier and runtime/bytecode behavior are unchanged.

> <a id="interface-boolean-expression-flow"></a>Boolean expression exception flow (2026-10-24): supported bool initializers, local assignments and return operands retain finite arithmetic exception outcomes. Literal/primitive bool reads, supported constant comparisons and short-circuit operators use the existing nonthrowing proof. A guaranteed comparison fault occurs before assignment or return and retains zero-division/checked-overflow identity. Typed bool local let declarations with independently proven nonthrowing initializers may exclude unreachable handlers. Skipped calls add no edge; potentially executed unknown calls stay conservative even if a later operand masks the result. No local constant propagation, interprocedural proof or runtime behavior changes.

> <a id="interface-arithmetic-nested-handler-flow"></a>Nested arithmetic handler flow (2026-10-23): the bounded finite analysis composes nested try/catch in source order, matching exact/base exception types and excluding shadowed or incompatible handlers. A handled original failure is removed from escaping candidates. A new failure inside a handler escapes to the enclosing scope; later sibling catches cannot intercept it. Supported normal completion, return and nearest-loop break/continue outcomes are retained. Reachable unknown operations and calls remain conservative. A separate proof accepts typed int local let declarations only when their constant arithmetic initializer is proven successful; unknown initializers and arithmetic faults do not qualify. A result with no arithmetic failures does not independently establish a general nonthrowing contract. All handlers remain parsed and type checked.

> <a id="interface-primitive-shadow-proof"></a>Speculative loop primitive shadow proof (2026-11-01): a direct primitive read can establish the type of an unparsed local declaration before a nested try. Initializers read the previous binding before the new name is bound. Block exit restores the outer type overlay; foreach bindings and object or unknown declarations stay masked. This lets supported char/float/decimal copy and comparison bodies exclude unreachable handlers while retaining object/unboxing rejection. It does not prove arbitrary arithmetic, casts, calls or exception paths safe, and all source still receives normal type checking.

> <a id="interface-unreachable-catch"></a>Proven unreachable catch paths (2026-10-20): an empty try body, or a body containing only a bare return, break or continue before any executable operation, has no language exception edge. Such handlers are still parsed and type checked, but their writes and transfers do not participate in interface flow joins or enclosing try write scans. Calls, expressions, declarations and other operations remain conservative; this proof does not infer arbitrary functions to be nonthrowing.

> <a id="interface-catch-loop-join"></a>Loop catch-entry joins (2026-10-20): the flow analysis includes the actual pre-try nominal type and all reachable tracked write types. Distinct conforming classes can join through one unambiguous most-specific common interface. Unknown or nonconforming candidates do not establish a fact. An initializer can throw before assignment, so the normal try transfer never overwrites the saved pre-try state. Lexical declarations and foreach bindings are scoped separately from outer locals; same-named reference fields are distinct storage targets. Handler-specific exception timing remains conservative.

> <a id="interface-status"></a>Implemented subset: interfaces may declare semicolon-terminated `void` method contracts. A class may list interfaces after `implements`; each contract must match a public instance method (decision 0088 removed async; implementations run at the call site). Assignable class references can be stored and passed as the interface type, and calls run at the call site through virtual dispatch. Checked `as` casts and boolean `is` tests accept an interface target and compare against the compiler-known implementing class names. Local-reference interface tests in if/while conditions, such as `while ((value is I) and ready) { ... }`, narrow locals inside the controlled body until direct writes. Parentheses and multiple positive `and` tests are supported; related conjunction targets choose the most specific interface, and an already conforming static class/interface type retains its members. Each local retains its original declaration contract independently of temporary flow types. Direct body assignment is checked against that declaration, then discards temporary narrowing, even for self-assignment or a known conforming value. Direct delete and consuming unbox also discard narrowing. New is tests or explicit casts may recover it; declared-type members remain available. Nested if/else-if branches snapshot the incoming local types separately, so a write in one branch does not affect sibling reads. Joins retain an incoming fact only when every fallthrough branch preserves it; returning branches are excluded. Shadow locals use separate slots. When both explicit if/else branches continue, their final states are joined per local through a unique most-specific common nominal interface. Identical interfaces, child/parent interfaces and siblings with a unique common ancestor are supported, including nested if/else and else-if joins. Missing facts, invalidated facts, unrelated types and ambiguous common ancestors add no proof; no intersection type is inferred. An explicit if/else with exactly one continuing branch exports its final interface state, captured before temporary condition proofs are restored. This also supports else-if exit chains; writes or consuming operations remain invalidated, and a fresh guard can establish a new fact. A no-else exit guard such as if (not (value is I)) { return; } additionally narrows the continuation using positive facts guaranteed by the false condition. The parser recognizes non-fallthrough return/break/continue/bare-rethrow paths conservatively. No exclusion-based type is inferred. Assignment/delete/consuming unbox still discard temporary facts, and the original declaration remains the assignment contract. Implicit no-else paths do not infer new common-interface facts. When both try and catch paths continue, their final local states join through a unique most-specific common nominal interface. While/foreach entry scans conservatively invalidate possible mutations; while condition proofs apply to each body entry and false-condition exit, and reachable condition-false, break, and foreach-exhaustion exits are joined. Body-only facts do not otherwise escape unless every reachable exit path guarantees them. Existing incoming parent facts survive a join when the reachable branch type is the same or more specific. Broader no-else/loop post-join inference and exception edges requiring edge-specific mutation states and ambiguous ancestor-set propagation across nested joins remain deferred. Consuming unbox in a condition suppresses proofs only for the consumed local binding; consuming a heap field/element preserves receiver-binding facts. Access, readonly-property and supported-target checks remain unchanged. Single-pass with bodies share the surrounding flow state: assignment/delete/consuming unbox discard facts for the original slot, and conditional joins and shadow slots follow the same rules. Target expressions are still evaluated once, left to right, and captured class/named-box targets remain usable after the original local changes. Consumption in a target expression discards facts before the body. Interface and trait values can be `with` targets since [decision 0108](../decisions/0108-with-properties-and-interfaces.md) (see 4.2). Synchronous try/catch snapshots incoming types and tracks slots assigned/deleted/consuming-unboxed on compiler-reachable try paths, including returning and nested exception paths. Compile-time unselected if/else-if arms and statements after terminal exits are not counted as writes. Catch starts with incoming facts except for slots possibly written on reachable try paths; it does not inherit new proofs from try. Normal and catch fallthrough states merge like conditional branches; returning/rethrowing branches are excluded. Unchanged and separately shadowed slots retain their facts. Failed extraction still retains the runtime reference, but static recovery needs a fresh test or cast. Before compiling a while/foreach header, a lexical scan of its complete header/body discards incoming facts for locals possibly assigned/deleted/consuming-unboxed there. The scan conservatively includes writes in nested loops and handlers unless it can prove a path unreachable. It skips constant-false branches and nested while(false) bodies, and skips unselected arms of compile-time constant if/else-if chains, including else arms after a constant-true branch. It excludes writes from return/throw/rethrow paths it proves cannot reach a loop exit, and from catch paths it proves terminate without break/continue, and retains writes on reachable break/continue paths. Statements after a terminal statement are excluded. The scan respects block-local let/var declarations and foreach item/key/value bindings. A declaration shadows only after its initializer and semicolon; a foreach binding shadows only inside its body. Initializer/source expressions still refer to the outer local and invalidate its facts when consuming it. The scan distinguishes local bindings from heap storage: dot-qualified field assignments do not count as same-named local writes, and delete/unbox of a field or indexed element does not consume the receiver binding. Parenthesized and casted/indexed receivers are distinguished from plain parenthesized locals; nested local consumption in indexes or call arguments is still detected. A shadow ends with its block, so later outer writes still invalidate outer facts. Earlier outer reads retain their facts. A while condition re-establishes guaranteed body proofs each iteration; later writes and nested branch/exception joins use ordinary invalidation rules. Foreach requires a fresh body test or cast for a mutated opaque local. Array/List/Map key and pair/pipe foreach share entry invalidation. A while false-condition exit applies only positive interface facts guaranteed by the condition after each re-evaluation, including after continue. Possible loop writes are invalidated before entry. If the body can be proven not to reach the next condition evaluation (currently straight-line statements, supported with/if/try-catch paths, and nested while/foreach statements followed by an outer terminal, without a reachable continue targeting the outer loop), first-iteration condition facts remain available in the body. A nested while whose condition is constant true and has no reachable break targeting itself cannot fall through; inner-loop breaks and transfers after terminal paths do not count as exits from it. The zero-iteration false-condition exit is joined with reachable break snapshots, retaining only common facts. Nested while bodies use the existing positive true-condition proofs, and their false exits use guaranteed positive false-condition proofs at each re-evaluation; writes and consuming operations still invalidate those facts. If a reachable continue or a body path can fall through to the next condition evaluation, loop-carried state remains conservative. Literal-true loops exit only through reachable breaks; other loop fixed points and stale facts remain conservative. Writes on a returning or rethrowing path are retained when an enclosing catch can rejoin the loop through fallthrough or break/continue; the apparent local exit does not remove those exception-edge writes. For while entry invariants, conditional paths guaranteed to terminate without a continue may exclude writes that only reach the current while break exit; the parser still captures those changed break states for the post-loop join. This exclusion does not apply to breaks targeting nested loops or to foreach exit restoration. Constant operands that cannot produce the selected truth value are excluded from alternative joins: false terms in a true `or` proof and true terms in a false `and` proof add no possible branch. Unknown alternatives remain conservative. A statically short-circuited right operand is still type-checked and emitted, but its local-consuming operations do not invalidate interface facts or enter enclosing catch write sets. Condition proofs exclude only slots consumed on reachable expression paths. Loop-entry scanning also excludes short-circuited operands identified in outer/nested if/while conditions and assignment/initializer right-hand sides, including grouped call arguments and array elements. Comma-separated arguments/elements are inspected independently; other expression shapes remain conservative. A constant-false result does not suppress reachable condition effects: the zero-iteration exit reflects those effects, and a skipped nested body still contributes its evaluated condition consumers to the enclosing loop entry. An `or` expression retains a local fact when every branch guarantees an interface for that same local and their declared interface ancestors have a unique most-specific common member. Identical/related targets retain their existing join; sibling targets may join through a parent, including diamond inheritance. Flat and nested OR/false-AND alternative groups intersect ancestor sets before the outer result is selected. Parentheses and negation preserve these sets, so an ambiguous inner pair may become unique with a later outer alternative. Only a unique final type is exposed to the body; no intersection type is created. A missing common ancestor or multiple incomparable most-specific ancestors supplies no fact. Simultaneous proof groups (true AND/false OR) retain the union of ancestor guarantees for each local from all operands. Outer alternative groups intersect these sets, so mixed AND/OR/negation conditions may resolve an otherwise ambiguous common ancestor. Atomic guarantees are retained independently of direct conjunction ambiguity. Direct conjunction narrowing keeps its existing related-type selection rule; anonymous intersections and arbitrary choices between incomparable types are not introduced. Missing facts or different locals in an alternative still remove the candidate. Matching method signatures alone do not imply common ancestry. A branch without a fact removes it. Negation flips the selected truth branch, and an explicit else block uses facts guaranteed when its condition is false. Outer false-branch facts apply to else-if conditions and branches, with separate branch states and write invalidation at their joins. An if/else with exactly one continuing branch exports that branch's final interface facts, while a no-else exit guard applies guaranteed positive false-condition facts; ambiguous/no-common-ancestor joins and interface intersections remain unsupported. Double negation and De Morgan forms use the same truth analysis. Explicit else blocks and else-if chains use the same branch-state merge. While/foreach use conservative entry mutation invalidation. While-condition proofs apply to each body entry and the false-condition exit; reachable condition-false, break, and foreach-exhaustion exits are joined. Body-only facts do not otherwise escape unless the reachable exit paths guarantee them. Explicit casts remain available where a proof has been discarded. Interface references may be elements of invariant arrays, Lists and Sets, and keys or values of Maps. Element reads and foreach locals retain the interface type; calls use the same dispatch as local references. The runtime collection descriptor retains the declared interface name followed by known implementing class names, so collections with different interface types remain distinct even if their implementers match. An interface may extend one or more interfaces with `interface Child extends ParentA, ParentB`. It inherits all parent contracts; matching same-name signatures merge, while conflicting signatures, duplicate parents, inheritance cycles and redeclaration of inherited method names are rejected. Parameter names need not match. Conforming classes must implement every inherited contract; child-interface references are assignable to parent-interface types, and casts, type tests and dispatch include transitive conformance. Collection types remain invariant. Default methods and fields are unsupported. Getter-only property contracts and direct WASM support were added later ([decision 0089](#wasm-class-objects)).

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

> <a id="interface-property-contracts"></a>Interface property contracts (decision 0063, 2026-11-24): an interface may declare `property Name: Type { get; }` or `property Name: Type { get; set; }` alongside its method contracts. A get-only contract is satisfied by a public instance property of exactly the same type, including an inherited property or one that also has a setter. A get/set contract requires a decision 0047 scalar setter, so its type is limited to int/bool/byte/char/float/decimal/string. Interface inheritance flattens property contracts like method contracts: identical contracts merge, while differing types or accessors, or a method and a property with the same name, are compile errors. Reading a contract through an interface-typed local, parameter, array/list element or call result runs the runtime class's getter synchronously and reads the current state like other property reads. Assigning through a get/set contract runs the runtime class's setter synchronously under the ordinary setter rules. Neither access is queued for a Tick. An exception raised by the getter or setter propagates to the caller's matching catch, as for direct class property access. The compiler builds a table of the known classes assignable to the interface, and the appended syscall 64 (InterfacePropertyDispatch) selects the accessor from the receiver's runtime class; opcodes, existing syscall numbers and the AloeBC container format are unchanged. Interfaces declare no synchronous methods and no accessor or method bodies. Trait methods (decision 0062) can satisfy method contracts (see 7.5). Value-returning async methods (L40, decision 0064), class property overrides and static interface members are outside this subset. Direct WASM runs interface property contracts, getters and setters, with the VM's results (decisions 0089 and 0097).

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

> <a id="trait-status"></a>Traits (decision 0062, 2026-11-24): a trait is a stateless set of methods that the compiler copies into classes. `trait Name [with A, B] { ... }` may contain methods (public, private/protected, or unmodified) with bodies, following the class method rules, plus `require method name(parameters): Type;` contracts. Fields, constructors, properties, static, virtual and override members are compile errors. A class applies traits after its optional `extends` and `implements` clauses: `class Name [extends Base] [implements I] with T1, T2 { ... }`. Only classes apply traits; structs and enums cannot. A trait may include other traits with `with`; a cycle is a compile error. At compile time every trait method of the class's trait closure becomes a method of the class; the VM, AloeBC and syscalls are unchanged. A method defined by the class itself wins. Two different trait methods with the same name, or a trait method with the same name as an inherited method, are compile errors unless the class defines that method. A trait included through several paths contributes its methods once. Each requirement must be met by a non-static method of the class, its base classes or another applied trait, with the same name, parameter types and return type. Trait method bodies may call, through `this.` or in `with (this)`, only methods of the trait closure and its requirements, and cannot access class fields or properties, neither as `this.Name` nor in `with (this)` ([decision 0132](../decisions/0132-trait-property-assignment-and-unclosed-literals.md)). Bodies are compiled once per applying class, so a trait that no class applies is not compiled. A trait name is a type, like an interface: classes applying the trait (and their subclasses) are assignable to it, and it can be used for locals, parameters, results, array elements, `is` and `as`. Through a trait-typed value only the trait's public methods can be called; they are dispatched by runtime class and run at the call site. Trait methods can satisfy interface contracts of the class (decision 0063). Inside a trait method, `__TRAIT__` is the name of the trait that declared the body, and `__CLASS__` is the applying class. Interfaces describe contracts without implementations; traits bring implementations and are also types. Trait state, structs applying traits, aliasing or excluding methods to resolve conflicts, and static trait members are outside this subset. Direct WASM supports traits of classes (decision 0089).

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

> <a id="trait-at-creation"></a>Applying traits at creation (decision 0105, 2026-12-22): `new C(arguments) with T` or `new C(arguments) with (T1, T2)` creates an object of a class that the compiler generates. That class extends `C` and applies the traits, so the rules for conflicts and `require` are those of `class D extends C with T1, T2 { }`. The arguments go to the constructor of `C`. Several traits need the parentheses, because a comma after a single trait belongs to the enclosing list. The value is assignable to `C` and to each trait, `is` and `as` hold for all of them, and `var` gives access to the public members of both. The same class with the same list of traits is one type. `print` shows the generated name, for example `User_with_Loud`; a number is added when a declared type already has that name, and programs cannot rely on the name. Structs, exceptions, Tasks, sealed classes and objects that already exist are compile errors. The VM, AloeBC and syscalls do not change, and direct WASM gives the same results.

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

(Trait details conform to upstream.) While/foreach entry analysis excludes writes in branches that can only break the current loop, provided exceptions cannot rejoin a back edge. Inner-loop breaks do not qualify. Each foreach implementation joins its own reachable break snapshots with the conservative exhaustion/zero-iteration state, so break-only mutations invalidate exit facts without invalidating repeated entry reads. Common-interface joins first discard incoming facts contradicted by any exit. Terminal-branch exclusion still records consumers in the evaluated condition, omitting only statically short-circuited operands. Foreach bodies proven to have no back edge preserve first-iteration facts. Their exhaustion exit uses the state after evaluating the source, representing zero iterations; entered break exits are joined separately, and source consumers remain effective. A limited nominal loop invariant preserves an incoming interface fact across self-assignment, parenthesized forms, complete class construction, or an outer local/global function whose declared nominal result conforms to that interface, including a final checked cast to a conforming class/interface. This preserves entry reads on later iterations and normal exhaustion facts; ordinary statement parsing still forgets the fact immediately after a direct write. Incompatible/unknown assignments or reachable consumers invalidate the invariant; arbitrary assignment expressions and general fixed points remain conservative. For bodies containing sequential statements and if/else-if/else branches, without nested loops or handlers, the compiler checks the nominal state on every reachable fallthrough/continue back edge. Return/throw/break paths do not contribute a back edge; branch joins retain only facts shared by continuing paths. A conforming restoring assignment can re-establish the incoming invariant after earlier incompatible/unknown assignments. Direct reads after a write still need a fresh guard. Reachable consumers clear the current path fact; a later nominal assignment may restore it before a back edge. Consumed slots cannot be restored by proofs from that same condition. Continues before restoration remain invalidating. Interface-test guards may also re-establish a candidate separately on true/false branch states, provided their guaranteed interface conforms to the incoming candidate. Shadowed names, missing alternative proofs, parent-only proofs for a child interface and reachable condition consumers cannot establish the invariant. Bounded loop transfer also enters with blocks, including nested with scopes. Target expressions evaluate once from left to right before the body; their reachable consumers clear path facts, and short-circuit analysis is independent for each target. Body declarations stay scoped, and break/continue/return retain their enclosing-loop/function targets. A body may restore a consumed or overwritten candidate before the back edge, while captured receivers retain their original target. Direct intermediate reads and incompatible break exits remain checked by ordinary parsing and exit joins. Nested while/foreach statements isolate their own break/continue edges and join zero-iteration or source-consumption exits, inner back edges and reachable breaks. Candidates survive only when every relevant path preserves them, including after nominal restoration. A nested while proven not to reach its own exit contributes no outer back edge. Synchronous catch-all and type-only catch try/catch analyzes normal flow from the incoming state and catch flow from cleared candidate facts; each reachable continuing path must restore the candidate. Loop-head transfer now iterates the finite set of known class/interface candidates plus unknown to a fixed point. It joins the first body entry with every reachable fallthrough/continue back edge using only a unique most-specific common interface. Nested while condition proofs are reapplied on every re-evaluation, and break states remain exits. This finite fixed point does not implement a general control-flow graph or intersection types.

> <a id="flow-precision-boundary"></a>Completion boundary of the flow analysis (decision 0079): no general control-flow graph, data-flow analysis or intersection types are added; the finite analysis above is the final rule. A try body keeps interface narrowing (its catch is unreachable) only when its statements consist of: scalar literals; constant int/float/decimal `+ - * /` with parentheses that cannot fail; direct reads of locals and parameters, copies of existing struct values and references, reference equality and validity checks (the earlier notes); field reads of typed structs, including nested chains; comparisons and boolean conditions over proven values; concatenation of proven strings (decision 0077); struct literals naming every field with a proven value (not exception, Error or Result literals); unshadowed enum members; and assignments of proven values. Calls, `new`, property getters, index reads and writes, member writes, arithmetic involving variables, failing constant arithmetic, casts, pipe operations, concatenation involving a call and struct literals that omit a field (its initializer runs) stay conservative: the catch is treated as reachable and the narrowing is dropped. This is the safe side; `is` tests or casts restore the narrowing. Extending the proof requires a new decision.

---

<a id="ch8"></a>

## 8. delete & invalid

<a id="validity-model"></a>

### 8.1 Reference validity model (valid / invalid)

> <a id="local-reference-validity"></a>Local validity/consuming-unbox prototype (2026-10-13): delete x; and unbox x support plain heap-reference locals/parameters (object, named box, class and array references). Delete invalidates that variable only, is idempotent and does not free the heap object or affect aliases/caller parameter copies/captured targets. var x:ReferenceType; starts invalid; uninitialized primitive/pipe declarations and typed-var initializers are unsupported. Reassignment can restore a valid reference. ref == invalid, ref != invalid and reversed equality checks are supported; invalid cannot be assigned or used as a normal value. unbox requires an expected primitive type from typed declaration/assignment/return, function/constructor/method/host argument, typed array element/write/index, primitive cast fallback or explicit Bool condition. Inferred var n = unbox x is rejected. Expected array types also propagate into literals in typed arguments/returns, allowing empty [] there. Extraction evaluates x once, preserves exact-kind/int32/finite-float payloads and clears x only on success. Invalid x raises InvalidReferenceException; wrong/corrupt boxes raise InvalidCastException, leaving x unchanged. Accessible reference fields/elements are described below; this/temporary references and pipes are not consuming targets. Accessing invalid locals through class/box getters, method receivers, array reads/writes/Length/foreach or with members raises InvalidReferenceException. Consumption in a getter follows the same rules (decision 0124). Explicit as casts keep their existing failure rules. Existing GC collects only when all roots/strong edges are gone. Operator/condition unboxing is described in section 5.2.2; direct WASM support was added later ([decision 0091](#wasm-values)). See [the local-validity decision](../decisions/0007-local-reference-validity.md). This example executes after AloeBC round-trip.

> <a id="reference-slot-subset"></a>Reference-slot consumption prototype (2026-10-13): delete and expected-type unbox now accept accessible reference fields (this/private with fields in the declaring class) and indexed reference-array elements, including nested array references and array-valued function/property/literal receivers. Receiver and index evaluate once and are retained in rooted temporary locals. unbox reads the captured slot, extracts an exact-kind valid box and clears that same slot only on success; failures preserve it. delete does not dereference the stored element and is idempotent for an invalid slot with a valid owner/index. Invalid owners and out-of-range indexes still fail. Separate aliases to the old object remain valid. Reference-array reads can return invalid for a cleared slot, allowing ==/!= invalid checks; dereference or consuming extraction then raises InvalidReferenceException. Ordinary array creation/set still require valid compatible handles and reject raw Null/scalars. Private reference fields use a marker-aware read path; primitive/pipe field reads retain existing behavior. Invalidation is visible at once to every reader (decision 0088). A getter can also consume references (decision 0124). Captured-slot read/extract/clear is not atomic across concurrent writers. Plain parenthesized locals/elements remain lvalues; property values, primitive/struct slots, this/pipes and temporary reference results are not consuming destinations. Operator/condition unboxing is described in section 5.2.2; direct WASM support was added later ([decision 0091](#wasm-values)). See [the reference-slot decision](../decisions/0008-reference-slot-consumption.md). This example executes after AloeBC round-trip.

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

Aloe models whether a reference is “valid” or “invalid”.\
`invalid` is **not assignable**, but may be used for validity checks.

```
var obj = new FizzBuzz();
delete obj;           // obj becomes invalid
if (obj == invalid) {
    print("invalid");
}
```

- `delete x;` invalidates the reference variable `x`.
- **`delete` must not throw.** It has no effect if the variable is already invalid.
- After invalidation, member access through `x` causes **InvalidReferenceException**.
- Other variables referencing the same object are not affected (invalidation is per-variable).
- Actual memory reclamation is decided by the runtime (GC).
- **Uninitialized references and invalid are not distinguished.** Uninitialized reference variables are treated as invalid.
- `invalid` is for checks only; `x = invalid` and `let x: Foo = invalid` are compile errors. The checks are `== invalid` and `!= invalid`.

### 8.2 Accessing invalid references

```
var obj: Foo;     // invalid
obj.Value;        // throws InvalidReferenceException
```

- Member access on invalid references always throws `InvalidReferenceException`.
- Even if the implementation can prove invalid statically, behavior is the same (optimizations are implementation-defined).

---

<a id="ch9"></a>

## 9. is Operator

```
if (obj is FizzBuzz) {
}




if (obj is ILogger) {
}




if (obj is Trait_A) {
}
```

- `is` performs runtime type checks when the RHS is a type name.
- Inheritance relationships are considered (Derived is also Base).
- It can be used with interfaces and traits.
- Reference validity is checked with `== invalid` / `!= invalid`, not with `is` (see 8.1).
- **Ambiguous name resolution is always a compile error.**
- The LHS must be an expression of a reference type, such as a class, an interface, a trait, `object`, an array or a collection. A value type such as `int` or a struct is a compile error (its type is known at compile time).
- The RHS must name a reference type. To test for a primitive value inside an `object`, name the box object (`o is Integer`). `o is int` is a compile error (decision 0118).

---

<a id="ch10"></a>

## 10. Collections (Arrays / Lists / Sets / Maps)

### 10.1 Arrays (T[])

<a id="new-array"></a>

### Arrays with a given length and Array.fill

`new T[n]` makes an array of length `n` whose elements all have the default value. `Array.fill(array, value);` sets every element to the same value (decision 0123).

```
var counts = new int[10];        // all 0
var names = new string[3];       // all ""
Array.fill(names, "none");

var grid = new int[2][];         // the elements are invalid references
grid[0] = new int[4];
grid[1] = new int[4];
```

- The default value is `0` for numbers, `false` for `bool`, `'\0'` for `char`, the empty string for `string`, and the member with the value `0` for an `enum`.
- In a `struct`, a field with an initializer gets that value and any other field gets the default value of its type. No constructor is called. The initializers run once, after `n`.
- Elements of class, interface, `object`, box and array types are invalid references. `a[i] == invalid` tests for them, and using one throws `InvalidReferenceException`.
- An `enum` without a member of value `0`, an exception, and a `struct` with a field of such a type have no default value, so they are compile errors.
- `n` is an `int` expression in the range 0 to 16,777,216. Outside the range, `ArgumentException` is thrown.
- An array of arrays is written `new T[n][]`. Only the first `[ ]` takes a length; the inner arrays are made separately.
- `Array.fill` is a statement without a value, and it takes arrays only, not Lists or Sets. The value is evaluated once, so with a reference type every element refers to the same object.
- `Array` is not a reserved word. A type or variable declared with that name takes precedence.

> <a id="array-subset"></a>Current array prototype (2026-10-13): fixed-length int[], bool[], byte[], char[], float[], decimal[], string[] and normal/bitfield enum or struct array literals, typed declarations, index reads and read-only Length on array-valued function/property returns, literals, local variables and parenthesized expressions are supported. foreach also accepts these supported array expressions, evaluating its target once and retaining that handle throughout the loop, including GC. Nested loops, break, continue and empty arrays are supported. Elements are read when their iteration begins, so later element writes through an alias are observed; reassigning an alias does not switch the captured target. Element writes accept indexed local arrays, array-valued function/property returns, literals and parenthesized expressions, including this-field and with-property array references. The target, index and assigned value evaluate once from left to right; bounds and element-kind checks happen at the write after the assigned value is evaluated. Writing through a getter-returned reference runs in the caller and affects shared aliases; a getter can write elements as a method does (decision 0124). Length is read-only and general scalar expressions are not assignable targets. Existing pipe foreach continues to require a pipe local. Constructor definite-initialization checks conservatively allow zero iterations, even for nonempty array literals. Empty [] literals require an expected array type from a typed declaration, assignment, argument, return or cast fallback. Elements, indexes and assigned values evaluate once in source order. Arrays are heap references: assignment, function parameters/returns, class fields and method arguments share the handle. foreach captures its target once and reads each element when that iteration begins; source-local reassignment does not change the active iterator. Array writes are visible at once to every reader (decision 0088). Indexing an array reference returned by a getter happens in the caller and reads its current elements; the getter does not copy or freeze the returned array. Indexes must be int within 0..Length-1; an index out of range raises IndexOutOfRangeException and invalid element values raise VmException. Int elements must fit signed int32; byte elements are 0..255, chars are UTF-16 code units, floats are finite binary32 values and decimals retain the existing decimal representation. Element kinds must match exactly. In byte[] declaration/assignment contexts, integer literals in 0..255 adapt to byte, including element writes; computed int values do not implicitly convert. Other numeric kinds do not implicitly convert or mix in an array. Mixed element types, incompatible array types and writes to Length are rejected. Resizing and other element types remain unsupported; direct WASM supports the arrays listed in decision 0081; Sets and Maps are described in sections 10.3 and 10.4; the basic List subset is described in section 10.2. Main args: string[] is still syntax-only. See [the array prototype decision](../decisions/0001-basic-array-subset.md) for heap/storage choices. The following example is executed by the current compiler tests. Enum arrays infer the nominal enum type from their first element or a typed declaration/assignment context, including empty literals. Reads and foreach items retain enum identity; writes, literals and function/class boundaries reject other enums and int values. Bitfield element expressions retain the existing mask/shift rules. The VM stores enum elements as signed int32 with reserved enum:\<Name>[] heap type names; nominal enum identity is enforced by the compiler, as for other enum values, and arbitrary bytecode carries no per-value enum tag. Struct arrays support existing reference-free struct values, including nested structs and enum fields. Elements retain nominal struct identity in inferred/typed literals, empty declaration/assignment contexts, indexing, foreach and function/class boundaries. Array aliases share the handle, while elements are immutable value snapshots: changing a local or foreach copy does not alter the stored element; assigning a whole element updates shared aliases while preserving previously read copies. Indexed struct results expose fields, read-only methods/getters and nested value-member chains. Direct values[i].field and nested-field writes are supported: capture the receiver and int index once, read the original struct snapshot, evaluate the RHS, rebuild the immutable field path and replace the whole array element. Bounds are checked by ArrayGet before evaluating the RHS, unlike whole-element writes; a RHS that changes the same element is overwritten by the rebuilt captured snapshot. Shared aliases observe the replacement and earlier copies remain unchanged. Byte literal conversion and nominal struct/enum field checks match local struct field assignments. Properties and method-result paths are read-only assignment targets. Getters can also assign them (decision 0124). No atomic read/modify/write guarantee is added. The VM uses reserved struct:\<Name>[] descriptors and requires Struct values with matching snapshot type names; field layout checks remain with existing struct construction/source validation, and no new opcode or bytecode layout is introduced. Nested arrays such as int[\][] and Point[\][] are supported as jagged arrays of shared non-null array handles, with the existing primitive/string/enum/struct base types. Each level has its own fixed Length. Consecutive indexes, inner Length, inner-array replacement and captured foreach retain the exact remaining array type; mixed base types or ranks are rejected. Typed declarations/assignments propagate the inner array type into empty and byte-literal contexts. An inferred nonempty first row also supplies the type of later empty rows; a context-free empty first row is rejected. Outer and inner assignments share handles rather than copying rows; struct leaf values retain their existing snapshot semantics and field write-back. Runtime descriptors add one [] per nesting level, for example int[\][], enum:Color[\][] or struct:Point[\][]. A nested element must be a live array handle whose runtime descriptor exactly matches the parent descriptor with its last [] removed. Null, class handles, scalar strings and incorrect ranks/types are rejected. Each nested element is a counted strong heap-field edge; GC retains children reachable only through an outer array, counts duplicate references and removes edges on replacement. This uses existing heap/reference graph rules; class/object array support is described below. String arrays support typed/inferred literals, empty declaration/assignment contexts, expression index reads/writes, Length, foreach and nested jagged arrays through existing function/class/getter boundaries. Elements must be String values; int/char/null elements and implicit conversions are rejected. Array aliases share updates, while previously read strings retain their original contents. Existing AloeValue.String stores immutable managed strings without Aloe heap ObjectIds, so string leaf elements add no object-reference graph edges; nested string-array handles retain ordinary strong edges. Empty strings, Unicode text and existing literal escapes preserve their contents through AloeBC. Main args: string[] remains a syntax-only entry parameter without injected command-line values; this change adds ordinary string arrays, not argument delivery or broader string APIs. Class arrays and object[] now support literals, typed empty contexts, reads/writes, Length, captured foreach, nested arrays and existing function/class boundaries. A class array accepts instances of its declared class and subclasses; inferred literals use the first element's static class. Array types are invariant: Derived[] cannot be assigned to Base[] or object[]. Use an explicit Base[] literal context to store derived instances. Indexed class elements expose public getters, including getter-result struct/array chains; methods and properties of an element can be used directly (see 4.3.2). A property with a setter can be assigned through an indexed class element; a private field cannot. Object[] accepts live Aloe heap Object handles, including class instances and array handles; the compiler boxes primitive values in typed object contexts; struct/pipe values remain unsupported and the runtime still rejects raw scalar/Null/dead handles. Reading object[] yields a statically opaque object without implicit downcasts or member access. Object equality now follows the reference-identity prototype below. Class descriptors encode the compile-time allowed runtime names, e.g. class:Base|Derived[]; base first, other assignable classes in ordinal order. The VM validates identifier syntax, uniqueness and exact membership, rather than independently reconstructing inheritance from bytecode. Nested descriptors require an exact immediate child descriptor. Shared handles use existing counted strong edges; duplicate references and generic object-array cycles are handled by existing reference groups. Unrooted parent and child groups may require successive existing GC passes for reclamation. The length of an array cannot be changed; checked reference casts are described in section 15.1. Interface-reference elements are also supported, with invariant collection types and the conformance checks described in [7.4](#interface-status).

> <a id="object-equality-subset"></a>Object identity equality prototype (2026-10-13): == and != compare stable Aloe heap ObjectIds for class instances and heap-backed arrays. Aliases, including base/derived and opaque object references, compare equal when their IDs match; separate instances with equal fields or arrays with equal elements compare unequal. GC bank movement does not change identity. Operands retain existing left-to-right evaluation and logical short-circuit rules. Every comparison uses the current references. The existing CmpEq/CmpNe instructions and AloeBC format are reused. Raw VM callers compare Object ID payloads without dereferencing or checking liveness; other-kind and Null behavior is unchanged. Two-reference equality remains identity-based. Object/scalar extraction and supported ordering are described in section 5.2.2; Struct values are compared field by field since [decision 0107](../decisions/0107-struct-setters-and-equality.md). Custom/structural equality remains unsupported; direct WASM objects were added later ([decision 0089](#wasm-class-objects)); checked reference casts are described in section 15.1. See [the identity decision](../decisions/0002-object-identity-equality.md). The following example runs in the compiler tests.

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

> <a id="list-subset"></a>Resizable List subset (2026-10-14): T() types and comma-separated parenthesized literals support int/bool/byte/char/float/decimal/string, normal/bitfield enums, structs, classes, object and named boxes. Nested and mixed List/array suffixes preserve each level's kind: int()() is List-of-List, int[\]() is List-of-array, and int()[] is array-of-List. Typed context supplies types to empty child literals. Length changes through List.Add(value) and List.RemoveAt(index), which mutate the shared handle; Add requires the exact element type and RemoveAt requires an existing int index. A changed length and changed elements are visible at once to every reader (decision 0088). Both operations can also be used in getters (decision 0124). Syscall36 ListAdd and37 ListRemoveAt are added without changing opcode/AloeBC encoding, so older runtimes cannot execute modules that use these operations. Indexing, Length, foreach, aliases, struct snapshot write-back, reference consumption and class fields reuse existing rules. List types remain distinct from arrays, and explicit reference casts require the exact collection shape. Nested runtime descriptors use nested:list:\<child> or nested:array:\<child>; no new opcode or codec format is introduced, and older runtimes reject these descriptors. Arbitrary Length assignment/Resize remain unsupported; direct WASM support was added later ([decision 0091](#wasm-collections)). Sets/Maps are described in sections 10.3/10.4. See [the basic List decision](../decisions/0011-basic-list-subset.md) and [the nested collection decision](../decisions/0012-nested-list-collections.md) and [the resizable List decision](../decisions/0014-resizable-list-operations.md). The example below returns 42 after AloeBC round-trip. Interface-reference elements are also supported, with invariant collection types and the conformance checks described in [7.4](#interface-status).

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

> <a id="set-subset"></a>Basic Set subset (2026-10-14): T{} declares a Set and {value, ...} creates one; an empty literal requires an expected Set type. Primitive scalar, string, normal/bitfield enum and statically named class or interface references are supported. Class/interface references compare by ObjectId identity; structs, generic object references and other references are rejected. Duplicate values collapse while retaining the first insertion position, and foreach follows insertion order. Count is read-only. Add(value), Remove(value), and Contains(value) require the exact element type; removing a missing value is a no-op. Clear() removes all values while preserving the shared Set handle and aliases. UnionWith(other), IntersectWith(other), and ExceptWith(other) require an exactly matching Set type and mutate the receiver. Union appends new values in source order; intersection and difference retain receiver order. Sets are not indexable or resizable by length. The shared heap handle preserves aliases and class reference edges. Changes are visible at once to every reader (decision 0088) and can also be made in getters (decision 0124). Syscalls38-40 and 48-51 do not change opcode/AloeBC encoding; older runtimes cannot execute modules that use these Set operations. See [the basic Set decision](../decisions/0015-basic-set-subset.md).

```
let st: int{} = {1, 2, 3};
let words: string{} = {"Aloe", "VM"};
```

### 10.4 Maps (map\<K/V>)

> <a id="map-subset"></a>Basic Map subset (2026-10-14): map\<T> means map\<string/T>; both forms are invariant. Explicit K/V forms support primitive scalar and normal/bitfield enum keys plus statically named class/interface-reference keys. Values support those types plus statically named class/interface references, generic object references, and named-box references; generic object keys, struct keys/values and nested collection types remain unsupported. Class/interface-reference keys compare by ObjectId identity and preserve strong heap edges. Class/interface-valued Maps preserve reference identity and strong heap edges; subtype values follow the existing class/interface assignability rules. Generic object values use existing object cast/boxing rules. Bracketed key:value literals infer types, and [] requires an expected Map type. Keys and values evaluate once in source order; duplicate keys keep their first insertion position and last value. Count is read-only; indexed reads throw KeyNotFoundException for missing keys. ContainsKey(key), Set(key,value) and Remove(key) are supported; `Set` and `Remove` are statements; an element is not assigned with an index. foreach(key in map) visits keys in insertion order. foreach(key, value in map) assigns both locals at the start of each iteration; Map changes in the loop body affect later iterations. Aliases and function/class boundaries retain one heap identity. Changes are visible at once to every reader (decision 0088) and can also be made in getters (decision 0124). Syscalls41-47 do not change opcode/AloeBC encoding; older runtimes cannot execute these operations. Direct WASM support was added later ([decision 0091](#wasm-collections)). See [the basic Map decision](../decisions/0016-basic-map-subset.md). The example below returns 42 after AloeBC round-trip.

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
```

- Internal representation is always int32.
- Enum types are also targets of type-based with, allowing shorthand access to enumerators (e.g., `with (Color) { Red; }`).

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

## 12. main Block (Entry point)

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

- `main()` is a special execution context rather than an ordinary method, and is executed once at program start.
- While main is alive, the set of Object References reachable directly or indirectly from main scope is the semantic Root of the program.
- main itself is outside Tick processing; it drives Ticks.
- `tick()` is callable only from main, may be implemented as a Runtime intrinsic or dedicated statement, and acts as a synchronous Barrier.
- When `tick()` returns, the run() of every running Task for the current Tick, Reference Graph / Reference Group / Reference Count updates, and Destruction Candidate evaluation have completed. Physical GC work is not part of `tick()`.
- `GC.debug` is a runtime-provided `public static property<bool>` readable and writable from main. It enables or disables GC Reference Graph / Plan / Sweep / Move / FreeBlock logging. It does not change VM instruction tracing or GC liveness decisions.
- While `GC.debug = true`, diagnostic output may include execution time and Aloe Heap usage for each GC work unit. A GC completion log should include at least `elapsedMs`, `heapUsedBytes` for live Object slots, and `heapReservedBytes` for all allocated Banks. Implementations that can inspect host managed memory may also report `managedBytes` as a reference value. Diagnostic implementations may additionally report separate `ReferenceGraph`, `Plan`, `Sweep`, `Move`, and `FreeBlock` phase timings plus a total.
- If GC debug was enabled at least once during a program run, the Runtime may emit a `[PERF]` summary when the program ends. The summary includes program execution `elapsedMs`, cumulative GC time `gcElapsedMs` for that run, and end-of-run memory metrics. Compilation time is not included in program execution time.
- `GC.require()` is a Runtime intrinsic callable only from main. It explicitly requests one normal unit of GC work while honoring the normal GC budget; an unfinished Plan may continue in later GC work.
- `GC.finish()` is a Runtime intrinsic callable only from main. It synchronously completes the currently requested unfinished GC cycle. If no active GC Plan exists, it is a no-op and must not start a new GC cycle. Liveness rules do not change, and the implementation may temporarily exceed the normal movement budget for this explicit blocking operation.
- When main returns, the program terminates and remaining Object Graph / Reference Group state may be destroyed.
- The existing entry-point rules define main's argument and return-value form; this section adds execution-context and Tick-driving semantics.

---

<a id="ch13"></a>

## 13. Standalone `_` (Removed)

Using a standalone `_` as an identifier has been removed and is prohibited.\
It has no special meaning for exit codes or discarded values; forms such as `_ = 0;` are compile errors.\
`main` returns `int`, and its exit code is returned with `return`.

---

<a id="ch14"></a>

## 14. swap Keyword

> <a id="local-scalar-swap-subset"></a>Accepted local scalar swap subset (decision0040,2026-11-04): swap(a,b); accepts two local-variable or parameter identifiers with exactly the same declared int, bool, byte, char, float, decimal or string type. Read both before writing either, preserving exact values; the same slot is a no-op. Lexical shadows resolve normally. No implicit conversion, boxing or nominal erasure. Field/property/index/call/compound operands and reference/enum/struct targets are rejected. Existing int/bool/byte/char/float direct WASM scalars are supported; string is also supported there (decision 0081), and so is decimal ([decision 0091](#wasm-decimal)). Future immutable bindings must reject swap writes. Existing stack transfers implement swap; no runtime or bytecode change.

```
var a = 10;
var b = 20;
swap (a, b);
print(a);
print(b);
```

---

<a id="ch15"></a>

## 15. Operators

### 15.1 as operator and ifnot (type casting and fallback)

> <a id="reference-cast-subset"></a>Checked reference-cast prototype (2026-10-13): E as T accepts class, object and supported array reference operands and targets. Class targets accept the declared class and known derived classes; array targets require the exact canonical runtime descriptor, preserving array invariance and rank. The operand evaluates once. Success returns the original live ObjectId without copying or allocation. An incompatible, Null or dead reference raises InvalidCastException; omitted ifnot is equivalent to ifnot throw. E as T ifnot F evaluates F only when the cast fails, then checks that its live reference matches T. F accepts a typed empty array context and can itself contain casts. F consumes a full expression: parenthesize a fallback cast before using its result in a larger comparison or arithmetic expression. Casts bind below unary operators and above multiplication; chained casts, parenthesized class getter reads and array indexing are supported. Method calls use existing local/with receivers. Cast checks do not change the target. Primitive identity casts are described below; struct/enum casts, numeric conversion and nullable casts remain unsupported; direct WASM support was added later ([decision 0089](#wasm-class-objects)); boxing/nonconsuming extraction are described in section 2.4. Class descriptors use the existing compiler-generated closed name allowlist; the VM does not reconstruct inheritance or authenticate arbitrary bytecode descriptors. See [the reference-cast decision](../decisions/0003-checked-reference-casts.md). This example executes in compiler tests.

> <a id="primitive-cast-subset"></a>Primitive identity-cast prototype (2026-10-13): as targets int, byte, char, float, decimal, string and bool/boolean are supported. Only the same runtime primitive kind succeeds, returning the original value; int must fit signed int32 and float must be finite. Different kinds, Null and incompatible heap references fail with InvalidCastException. as does not perform numeric conversions or parsing; matching-box extraction is described in section 2.4. For example, 1 as float and 1 as byte fail rather than convert. Same-kind casts preserve float negative zero, decimal precision and String contents. ifnot is evaluated only on failure and must have the exact target type or a matching box implicitly extracted in that expected context, with existing in-range byte literal context allowed for the fallback alone. The operand runs once; omitted ifnot equals ifnot throw. Existing cast precedence/chaining and full-expression fallback rules apply. Enum/struct/pipe operands and enum/struct targets remain unsupported; source checks prevent nominal enum erasure. Matching boxes now unbox to primitives and primitives can box as object; named box APIs are described in section 2.4. Direct WASM support was added later ([decision 0091](#wasm-values)). See [the primitive-cast decision](../decisions/0004-primitive-identity-casts.md). The following example is executed by compiler tests.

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

Aloe does not have a parenthesized cast; it uses the `as` operator for type casting. `as` throws `InvalidCastException` on failure. With `ifnot`, a fallback value or `throw` can be specified.

```
let o: object = 123;                 // boxing: Integer




let i1: int = o as int;              // OK (unboxing); on failure throws InvalidCastException
let i2: int = o as int ifnot -1;     // on failure use -1
let i3: int = o as int ifnot throw;  // on failure throw InvalidCastException (same as omitted)
```

- If `T` is a reference type in `E as T`, runtime type checking is performed.
- If `P` is a primitive in `E as P`:
  - If `E` is primitive `P`, it succeeds as-is.
  - If `E` is the corresponding box object (e.g., `Integer`), it succeeds by unboxing via `ToXxx()`.
  - Otherwise it fails (`InvalidCastException`).
- Omitting `ifnot` is equivalent to `ifnot throw`.
- `ifnot throw` throws `InvalidCastException`.
- `as` does not perform conversions (no numeric conversions, no parsing, etc.). Numeric conversion uses the `aloe.system` functions of decision 0080.

### 15.2 Operators (arithmetic / comparison / logical / bitwise)

Combinations that the types do not allow are compile errors.

- Arithmetic: `+`, `-`, `*`, `/`, `%`. A mix of `int` and `float` becomes `float`; a mix of `decimal` and `int` becomes `decimal`.
- Unary: `-x`, `+x`, `~x` (int), `not x`. `-x` is `0 - x` and `+x` is `0 + x`, so a `byte` operand gives an `int`. Negating `-2147483648` throws `OverflowException` (decision 0117).
- Integer division truncates toward zero (`-7 / 2` is `-3`), and the remainder has the sign of the left operand (`-7 % 2` is `-1`). `-2147483648 / -1` throws `OverflowException`; `-2147483648 % -1` is `0`. Arithmetic on two `byte` values gives an `int` (decision 0124).
- Comparison: `==`, `!=`, `<`, `<=`, `>`, `>=`
- Logical: `and`, `or` (short-circuit)
- Strings support only `==` and `!=`, which compare the sequences of UTF-16 code units. `char` values are ordered by their UTF-16 code unit. Ordering strings, `bool` or `enum` values is a compile error (decision 0124).
- Bitwise (int / bitfield enum): `&`, `|`, `^`, `<<`, `>>`
- Assignment: `=`

### 15.3 Operator precedence

From high to low: unary, multiplicative, additive, shift, comparison / equality / `is`, `&`, `^`, `|`, `and`, `or`, `|>`, assignment. Comparison, equality and `is` are one level and do not chain: write `(a < b) == c`, not `a < b == c`.

<a id="pipe-forward-operator"></a>

### 15.4 |> operator (pass a value as the first argument)

`x |> f(a, b)` means `f(x, a, b)`, and `x |> f` means `f(x)` (decision 0095).

- It has the lowest precedence of the binary operators and is left associative: `a + b |> f` is `f(a + b)`, and `x |> f |> g(1)` is `g(f(x), 1)`.
- The left expression is evaluated first, once; the arguments on the right follow from left to right (the same order as `f(x, a)`).
- The right side is a function name (a top-level function, or the short form of a method of the same class or struct) or a local of a function type. Without parentheses only the left value is passed. `obj.m`, `Class.m`, lambdas and built-ins such as `print` are compile errors.
- The left value must be assignable to the first parameter. A function without parameters, a void left side, and a void function used as a value are compile errors.
- `|>` does not connect pipes (pipes use `|` and `|:`, chapter 18). Direct WASM gives the same results.

```
function twice(x: int): int { return x * 2; }
function sub(a: int, b: int): int { return a - b; }
print(10 |> sub(3));               // sub(10, 3) = 7
print(3 |> twice |> sub(1));      // sub(twice(3), 1) = 5
```

<a id="unbox-operator"></a>

### 15.5 unbox operator (consuming unboxing)

`unbox` extracts a primitive value from a reference variable and invalidates the variable on success. This is a “consuming unboxing” (move-like unboxing).

```
let o: object = 123;         // boxing: Integer
let i: int = unbox o;        // i = 123, o becomes invalid
```

- The operand of `unbox` must be an assignable reference variable (an lvalue).
- `unbox x` may only be used in contexts where the expected type is fixed to a primitive `P`.
- Evaluation rules (`x` is evaluated exactly once):
  - If `x` is invalid: throw `InvalidReferenceException` (and `x` does not change).
  - If unboxing fails: throw `InvalidCastException` (and `x` does not change).
  - If unboxing succeeds: return the value, then invalidate `x` as if `delete x;` were executed.
- Unlike implicit unbox casts, `unbox` consumes the reference variable on success.

---

> <a id="wasm-scalar-subset"></a>Current direct WASM scalar prototype (2026-10-19): synchronous free functions support typed Int, Float, Bool, Byte, Char, and enum parameters, locals, and returns. Int maps to i64, Float to IEEE 754 binary32 (f32), and Bool/Byte/Char to i32; Char is zero-extended from one UTF-16 code unit. Numeric operations with at least one Float accept Float/Int/Byte operands; arithmetic follows VM binary32 promotion, and mixed comparisons widen to f64 to preserve VM int32-vs-float ordering. Float modulo uses binary32-preserving scaled subtraction and follows the dividend sign. It traps for a non-finite dividend, a NaN divisor, or a zero divisor; an infinite divisor follows VM behavior and returns the finite dividend. Other runtime guards trap non-finite results, multiplication/division underflow to zero from nonzero operands, division by zero, out-of-range numeric operands, and non-finite Float parameters. Decision 0080 numeric conversions without decimal (to_int, to_float, to_byte, to_char) lower to truncation, nearest-binary32 rounding and range guards with the VM results; failures trap. Strings and arrays follow decision 0081 (next note). Decimal operations, other Syscalls, and object operations were outside this prototype; the notes below describe what direct WASM supports now. Source and AloeBC checks preserve scalar distinctions across shared physical WASM types.

> <a id="wasm-string-array-values"></a>Direct WASM strings and arrays (decision 0081): string and the fixed-length arrays int[], float[], bool[], byte[], char[], string[] and enum arrays work in locals, parameters and returns between functions inside the module. Supported operations are string literals, `+`, `==`/`!=` and `print`, and array literals, indexed reads and writes, `Length`, `foreach` and identity comparison, with the VM results. An index out of range throws `IndexOutOfRangeException` (decision 0120) and using a deleted array throws `InvalidReferenceException` ([decision 0125](../decisions/0125-wasm-and-repl-parity-fixes.md)); both trap when nothing catches them. Values are WebAssembly GC references reclaimed by the engine, so such modules need an engine with WasmGC (Node.js 22, Chrome 119 or later); scalar-only modules do not. `print(string)` calls the host function `aloe.print_string(externref)`, and the host reads the text with the exported functions `aloe_string_length(ref): i32` and `aloe_string_char(ref, i32): i32` (UTF-16 code units). Functions with string or array parameters or returns are not exported. Since [decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md) (2026-12-22) they are: see [the boundary note](#wasm-boundary). Array literals are limited to 10000 elements. An .aloebc file made by a normal compilation carries no string/array type information; compile the source with aloe2wasm. Lists, Sets, Maps, nested, decimal, struct and object arrays were outside this decision; they work since decisions 0091 and 0097 (item 5).

> <a id="print-type-names"></a>`print` of references and structs (decision 0097, 2026-12-18; user decision): the VM and direct WASM print the type name. Arrays, Lists, Sets, Maps, pipes, function values and structs print their static type as written in source (`int[]`, `int()`, `string{}`, `map<string/int>`, `(int) -> int`, `Pair`). Class, interface and `object` references print the class of the object itself, a box prints the type of its value (`int`), and an exception prints its `TypeName`. An invalid reference prints `null`. Before this decision the VM printed `object#` with a heap number, and `<Struct>`. Tasks still print `task#` and their identity.

> <a id="wasm-class-objects"></a>Direct WASM class objects (decision 0089, part 13a, 2026-12-09): classes (with `extends`, virtual and override methods and traits), interfaces with method and getter-only property contracts, constructors, instance fields, public property getters, static fields, static properties and static methods, `is` and `as` between class and interface types, and `lock` work in direct WASM with the VM results. An object is a WasmGC record, the same `(array (mut anyref))` as an exception value (decision 0082): element 0 holds the class name and the fields follow; int and float fields are boxed, and bool, byte and char fields are i31 values. A virtual, interface or trait-view call goes through one generated function per call-site descriptor that compares the class name. Static fields are mutable anyref globals. A failed `as` raises InvalidCastException, and using an invalid reference (for example a reference field that was never assigned) raises InvalidReferenceException, with the VM's messages; uncaught, they trap. Reading a scalar or string field that was never assigned, an error in the VM, traps. Direct WASM runs one thread, so `lock` only checks that its target is valid (InvalidReferenceException "lock target is null or invalid.") and keeps no owner or re-entry count; the compile-time checks of `guarded`, `own` and `owners` apply as in the VM. Functions with object parameters or returns are not exported. Property setters, including interface ones, work since decision 0097; printing objects works since decision 0097 ([print of references](#print-type-names)); casts from `object` to arrays or maps work since decision 0097 (item 5), and Lists, Sets and Maps since part 13c-2; Tasks are described in [the Task note](#wasm-tasks), and structs, boxes and object arrays in [the value note](#wasm-values). Since [decision 0106](../decisions/0106-wasm-object-with-and-unimplemented-calls.md) (2026-12-22), `with` blocks work on objects and named boxes, and sources may call methods and properties of an interface or trait that no class implements: such a reference is always invalid, so the call throws `InvalidReferenceException` before its arguments are evaluated, as in the VM.

> <a id="wasm-tasks"></a>Direct WASM Tasks (decision 0090, part 13b, 2026-12-11): Task construction, fields, `start()`, `stop()`, `delete`, method calls (which run at the call site), `tick()` and a Task deleting itself work in direct WASM with the VM results. A Task is a record like an object: element 0 holds the type name, then come its identity, state, active entry count, slot and type index, and then its fields. Each Task type keeps a slot table and a stack of free slots in globals, as the VM's Task pool does, so a new Task reuses the most recently freed slot of its type, identities start at 1 and only grow, and `print` of a Task shows `task#` and its identity. `tick()` takes a snapshot of the running Tasks in type declaration order and then slot order, and calls `run()` of each one that has not been deleted in the meantime; an exception from `run()` leaves `tick()`, and later ticks continue. A failed constructor deletes its Task. Using a deleted Task raises InvalidReferenceException with the VM's messages. A Task that deletes itself throws an internal exception that only `finally` blocks see; catch blocks, including untyped ones, do not catch it. A catch block inside such a `finally` can handle a new error, an error that escapes the `finally` reaches the caller of the Task entry, and otherwise that call returns normally. When a Task deletes itself in a `finally` that runs because of an exception, that exception reaches the caller, as in the VM (decision 0125). Functions with Task parameters are not exported. Since decision 0101 (2026-12-20) the host reads the VM's LastTaskFailure through two exports of every module that uses Tasks: `aloe_task_failure_id()` returns the identity (i64) of the Task whose `run()` failed last in `tick()`, or 0, and `aloe_task_failure_text(part)` returns a string reference for the Task type (0), the method (1), the exception type (2) or the message (3), or null; the host reads it with `aloe_string_length` and `aloe_string_char`. A later failure replaces the record, a later successful `tick()` keeps it, and it stays readable after a trap. As in the VM, Tasks run one after another. Decimal Task fields work since decision 0091 (part 13c-3), with the VM's results.

> <a id="wasm-values"></a>Direct WASM structs, boxes and object arrays (decision 0091, part 13c-1, 2026-12-11): struct values (literals, constructors, fields, nested structs, properties, methods and `with`), boxing to `object` and the named boxes (Integer, Byte, Char, Float, String, Boolean), `as` to a primitive or a box with and without `ifnot`, implicit unboxing in operators, `unbox`, `invalid` and `delete` of a local, a reference field or an array element, and arrays of class, interface, `object` and named-box references work in direct WASM with the VM results. A struct value is a record like an exception value; writing a field makes a changed copy, as the VM does. A box is a record whose element 0 is the VM's box type name (for example `box:int`) and whose element 1 is the value; each boxing makes a new box, and `==` between references compares identity. A failed cast raises InvalidCastException and `unbox` of an invalid reference raises InvalidReferenceException, with the VM's messages. The invalid reference is a null reference. An array of references is a WasmGC `(array (mut anyref))` with the index checks of the other arrays. In direct WASM, `object` holds class objects and boxes; decimals since decision 0097 (item 5) and Lists, Sets and Maps since [decision 0100](../decisions/0100-wasm-collection-fields.md), and arrays since [decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md) (2026-12-22): an array stored in `object` is wrapped in a record whose element 0 is `array:` and its runtime name, so `print`, `is`, `as` and `ifnot` see its exact type and `==` compares the array itself, as in the VM. `Result<T>` follows with pipes (W16), decimal values and decimal boxes in part 13c-3 ([the decimal note](#wasm-decimal)), Lists, Sets and Maps in part 13c-2 ([the collections note](#wasm-collections)). Since decision 0097 item 5 (2026-12-19), `object` also holds decimals, and arrays, Lists, Sets and Maps may have decimal, struct, exception, array and List elements (for example `decimal[]`, `Pair[]`, `int[][]`, `int()[]`, `int[]()`, `decimal{}`, `map<decimal/int>`) with the VM's results; a struct cannot be stored in `object` in the VM either. Since [decision 0126](../decisions/0126-repl-constants-and-object-storage.md) (2026-12-29), `object` also holds function values and pipes, and `as` and `is` accept an array, List, Set or Map with a target type that never matches: as in the VM, the result is InvalidCastException or `false` at run time.

> <a id="wasm-collections"></a>Direct WASM Lists, Sets and Maps (decision 0091, part 13c-2, 2026-12-14): List, Set and Map locals, parameters and return values of int, float, bool, byte, char, enum, string and class, interface, object or named-box elements (Map keys and values alike) compile to direct WASM with the VM's results: literals (Set literals drop repeats keeping the first position; a repeated Map key keeps its first position and its last value), indexing, `Length` and `Count`, `List.Add` and `List.RemoveAt`, `Set` `Add`/`Remove`/`Contains`/`Clear`/`UnionWith`/`IntersectWith`/`ExceptWith`, `Map` indexing/`Set`/`Remove`/`ContainsKey`, aliases, and `foreach` in insertion order. A collection is one shared record (its runtime type name, an items record with spare capacity and a count); Sets and Maps search linearly, so the order is always the VM's. Out-of-range indexes (IndexOutOfRangeException), missing Map keys (KeyNotFoundException) and ints outside 32 bits (VmException) throw the same exceptions and messages as the VM. The compiler records each collection's full type name in an optional AloeBC type-name section (0x06) that is written only for direct WASM modules with collections, so other modules are unchanged. Since [decision 0100](../decisions/0100-wasm-collection-fields.md) (2026-12-20), Lists, Sets and Maps also work in class instance fields and in `object`, with the VM's results: a field read names the collection type, the record is stored without a box, and print, is, as (with ifnot) and == treat it as in the VM (print shows the source type, such as int()). Struct fields cannot hold references in the language itself. Nested collections, such as int()() and int()[], work since decision 0097 (item 5).

> <a id="wasm-decimal"></a>Direct WASM decimal (decision 0091, part 13c-3, 2026-12-14): decimal literals, locals, parameters, return values, class fields, `+ - * / %`, comparisons, mixing with int and byte operands, `print`, `to_int`/`to_byte`/`to_float`/`to_decimal`, and boxing to `object` and `Decimal` with `as`, `ifnot` and `unbox` give the results of .NET's System.Decimal, as the VM does. A decimal is an immutable WasmGC struct laid out like `decimal.GetBits` (96-bit mantissa, scale and sign); generated helpers compute each exact result with 32-bit limbs and round it like .NET (half to even, with the same division steps), and print gives the invariant text (a negative zero prints without a sign). Overflow, the multiplication and division underflow checks, division and modulo by zero, and the conversion range errors throw the VM's exceptions and messages. Only modules that use decimals get the decimal type and helpers, so other modules are unchanged. Decimals at the exported function boundary work since [decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md) ([the boundary note](#wasm-boundary)). Decimal arrays and decimal elements of Lists, Sets and Maps work since decision 0097 (item 5), and decimal exception fields with the VM's results; + concatenates only two strings in the language itself.

> <a id="wasm-boundary"></a>Direct WASM exported function boundary ([decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md), 2026-12-22): functions whose parameters and return are scalars, strings, decimals or arrays of int, enum, float, bool, byte, char or string are exported; functions with other references (class objects, `object`, structs, Tasks, Lists, Sets, Maps, and arrays of decimals, structs, objects or arrays) are not. The host holds the strings, arrays and decimals as opaque values and makes and reads them with exports that a module has only when its signatures use those kinds: `aloe_string_new`, `aloe_string_set_char`, `aloe_string_length` and `aloe_string_char` (decision 0086); `aloe_array_length(array)`; `aloe_K_array_new(length)`, `aloe_K_array_get(array, index)` and `aloe_K_array_set(array, index, value)` for K = `int` (also enums, i64), `float` (f32), `bool`, `byte`, `char` (i32) and `string`; `aloe_decimal_new(lo, mid, hi, flags)` and `aloe_decimal_bits(decimal, part)` with the parts of `decimal.GetBits`. New arrays start with zeros, or empty strings; a set keeps the element in its range (a bool is 1 for any nonzero value, a byte keeps 8 bits and a char 16). A null argument, an index out of range, a part other than 0 to 3, or decimal flags with a scale above 28 or other bits set trap. `_start` stays scalar-only.

> <a id="wasm-pipes"></a>Direct WASM pipes and filters (decision 0093, W16 part 1, 2026-12-14): `pipe<T>.create()` and `create(n)`, `write`, `close`, `foreach` over a pipe, user `filter`s and their binding and chaining (`|:`, `| filter(f) |`) give the VM's output and order. main and every filter are execution contexts with the VM's FIFO ready queue, wait queues and 1024-instruction quantum (each executed AloeBC instruction counts, a retried blocking operation counts again, synchronous property getters and static members count nothing and may not block). Pipe errors are catchable VmExceptions with the VM's messages; a deadlock rejects the run with the VM's message; an uncaught filter exception traps. Modules that use pipes need a JSPI host (Node 24+, Chrome 137+): the module imports `aloe.pipe_switch` (a `WebAssembly.Suspending` function) and `aloe.pipe_deadlock`, exports `aloe_pipe_context`, and `_start` is called through `WebAssembly.promising`; `AloeWasmCompiler.PipeSchedulerScript` is the glue. Standard filters (part 2): `tolower`, `toupper`, `ltrim`, `rtrim`, `trim`, `lineSplit`, `startswith`, `contains`, `strstr`, `join`, `camelcase`, `pascalcase`, `snakecase`, `quote_meta`, `urlencode`, `urldecode`, `htmlspecialchars`, `htmlspecialchars_decode`, `strip_tags`, `bin2hex`, `base64encode`, `base64decode` and `utf8` run one step per scheduler turn like the VM and give the VM's results; case mapping, white space and `Regex.Escape` use tables built from the compiling .NET runtime, so a VM on another .NET version may differ for newly added Unicode characters. Part 3 (2026-12-15): the condition, switch, while and map stages (decisions 0055, 0056 and 0077) are compiled to typed code once per bound stage; `pipe<Result<T>>`, `Result.Ok`/`Result.Err`, Result filters with failure pass-through and the failing filter and stage, and the VM's InvalidOperationException for `Value` of an Err or `Error` of an Ok work as in the VM; pipes of collections, structs and other values carry references; pipes may be used together with Tasks, and a pipe read or write that would block inside Task code (a `tick()` `run()`, a Task method or constructor) fails with the VM's "would block" VmException. Part 4 (2026-12-16): `html_entity_decode` (WebUtility.HtmlDecode, with the named-entity table of the compiler's .NET), `number_format` (decimal.ToString with the invariant culture: the standard formats C, E, F, G, N, P and R and custom formats; a spec .NET rejects fails each value), `csvenode`, `csvdecode`, `parse_str`, `json` and every `sort` (int, string, byte, bool, char, float and decimal elements, `desc`, and keyed struct sorts; stable like the VM) give the VM's results; an input the VM rejects fails the run in the VM and traps in direct WASM. Part 5 (2026-12-16): the hashes `sha256`, `sha1`, `md4` and `crc32` give the VM's digest bytes and read their input like the VM (sha1 and sha256 up to 4096 bytes a turn, crc32 every queued byte, md4 one byte a turn), so the order of output across contexts matches; `shuffle`, AES, zip and tar stay compile errors in direct WASM (decision 0093 item 3). Modules without pipes are unchanged.

> <a id="wasm-host-imports"></a>Direct WASM host imports (decision 0086): a module imports only the host functions it uses. `extern static method`s are imported from the module `aloe_extern` under their binding name (for example `"neon.Input.isDown"`); an extern method that nothing calls is not imported. int and enum values are i64 (JavaScript BigInt), float is f32, bool is i32 and string is an opaque reference: the host reads it with `aloe_string_length`/`aloe_string_char` and creates a returned string with the exported `aloe_string_new(length)` and `aloe_string_set_char(text, index, codeUnit)`. In a module that handles exceptions, a JavaScript exception thrown by an implementation is caught through the imported tag `aloe.js_tag` (pass `WebAssembly.JSTag`) and becomes `HostException`, whose Message is the string the import `aloe.error_message(error)` returns; recommended: `"<error name>: <message>"`, like the VM's `"<.NET type>: <message>"`. In other modules the JavaScript exception passes through to the caller. `log`/`log_ex` call `aloe.log(level: i32, text)` with the same text as the VM (log_ex appends `" (TypeName: Message)"`); a level that is not exactly one LogLevel fails with VmException before the call, and the host decides which levels to write. `exit(code)` calls `aloe.exit(code: i32)`, which should end the run by throwing; Aloe catch and finally do not see it, and the module traps if it returns. An `exit` called by the code of a Task, a filter or the error handler is a VmException with the VM's message and does not call `aloe.exit` (decision 0125). `readLine()` and `sleep(ms)` have their own imports (see the next note); other input and time functions are provided by the host as extern static methods.

> <a id="wasm-runtime-features"></a>Direct WASM runtime features (decision 0097 item 6, 2026-12-19): `readLine()` calls `aloe.read_line()`, which returns a string made with the exported `aloe_string_new`/`aloe_string_set_char`; a null result is the empty string, like the VM at the end of input. `sleep(ms)` fails with the VM's VmException for a negative duration before the call and then calls `aloe.sleep(ms: i32)`. Both imports are synchronous; a browser host that wants to wait can wrap them in `WebAssembly.Suspending` and call the export through `WebAssembly.promising` (not required). The runtime constants have the values the VM gives in a browser: `ALOE_OS` `"Unknown"`, `ALOE_TARGET` `"wasm"`, `ALOE_BINDIR`, `ALOE_PLUGINDIR` and `ALOE_DIR_SEPARATOR` the empty string, `ALOE_MAX_PATHLEN` 0; they are constants in the module and import nothing. `set_error_handler`/`clear_error_handler` behave as in the VM: when an exception leaves a function the host called and the registered levels include Fatal, the handler runs with `LogLevel.Fatal`, the VM's message (`TypeName: Message` for an exception thrown by Aloe code, the Message for a runtime failure) and an ExceptionInfo; an exception inside the handler is ignored, and the module then traps as before. It imports nothing.

> <a id="int-bitwise-subset"></a>Current compiler int bitwise subset (2026-10-11): &, | and ^ accept two int operands; unary \~ accepts int; << and >> accept an int value and int shift count. Results are int. Operands are checked against signed int32 limits at execution, and shift counts must be 0..31. Left shifts discard higher bits; right shifts extend the sign bit. A shift count outside 0..31 throws `ArgumentException` in the VM and in direct WASM (decision 0124). Byte, bool, char, float, decimal, normal enums and int/bitfield enum mixing are compile errors. Existing same-type bitfield enum operations retain enum identity. Comparisons bind more tightly than bitwise operators, so write `(value & mask) == mask` for bit tests.

<a id="ch16"></a>

## 16. Exceptions

> <a id="exception-status"></a>Implemented synchronous subset: `try { ... } catch { ... }` catches any .NET exception raised while executing Aloe bytecode in the same synchronous call stack, including synchronous callees. A type-only clause such as `catch (ZeroDivisionException) { ... }` catches an exception assignable to one of the existing supported exception classes; multiple clauses in one try are tested in source order and the first assignable type handles the exception, with catch-all permitted only as the final clause; a nonmatching exception continues to an outer handler or escapes the VM. Supported names are `Exception`, `SystemException`, `ZeroDivisionException`, `InvalidReferenceException`, `InvalidCastException`, `OverflowException`, `ArgumentException`, `IndexOutOfRangeException`, `KeyNotFoundException`, `FormatException`, `InvalidOperationException`, `VmException`, and `HostException`. Catch clauses can bind the exception ([decision 0049](#catch-exception-info-bindings)). Bare `throw;` rethrows the active exception and is valid only inside a catch block. User exception types and `throw` with an exception value are described in [the exception values note](#exception-values-contract). The separate `as T ifnot throw` cast fallback remains supported. Exceptions in methods and Tasks propagate to the caller, and a failed Tick is not rolled back ([decision 0088](#async-errors-contract)). Decision 0082 (W15, 2026-12-05) later adds direct WASM support for synchronous try/catch/finally, throw, rethrow, user exception types, ExceptionInfo and catch bindings with the VM's type names and messages; uncaught exceptions trap.

> <a id="synchronous-finally-subset"></a>Implemented synchronous finally: `try { ... } finally { ... }` and ordered catch clauses followed by finally are supported in free functions, class instance methods and class constructors. Finally runs once on normal exit, return, break, continue or exception. Return values are captured first; a finally exception replaces the pending transfer or exception. Outward return/break/continue from finally are rejected; its own nested loops may break/continue. Bare throw requires a catch nested inside finally. Finally uses outer lexical bindings; interface facts are conservative. Async and struct contexts remain unsupported. Decision0045 adds synchronous static scalar methods. See decision 0044. Decision 0082 (W15, 2026-12-05) later adds direct WASM support for synchronous try/catch/finally, throw, rethrow, user exception types, ExceptionInfo and catch bindings with the VM's type names and messages; uncaught exceptions trap.

> <a id="synchronous-static-scalar-subset"></a>Synchronous static scalar methods (2026-11-05): `public static method name(...): T` supports int/bool/byte/char/float/decimal/string parameters and results, plus void results. Explicit `ClassName.name(...)` calls run immediately in the current synchronous stack; scalar results are expressions and void calls are statements. Ordinary type/arity checks, left-to-right argument evaluation, recursion and synchronous try/catch/finally apply. They neither enqueue a Tick callback nor provide this or implicit instance access. Private/protected, virtual/override, inherited lookup, overloads, static state, type-based with shorthand, reference/enum/struct signatures and direct WASM remain outside this subset. Static async commands were removed by decision 0088. See decision0045.

```
try {
}
catch (e) {
}
finally {
}
```

### 16.1 Standard exception overview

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

- `InvalidReferenceException` is thrown for invalid reference access (see Chapter 8).
- `InvalidCastException` is thrown for cast failures via `as` / implicit unbox casts / `unbox`.
- `OverflowException` is used for both overflow and underflow.
- `ZeroDivisionException` is thrown for division by 0 / 0.0.
- `IndexOutOfRangeException` is thrown for an array or list index out of range, and `KeyNotFoundException` for reading a key that a map does not have (decision 0120). `RemoveAt` of a list also throws `IndexOutOfRangeException`.
- `FormatException` is thrown when a string cannot be converted to a number by `Integer.Parse`, `Byte.Parse`, `Float.Parse` or `Decimal.Parse` (see 2.4.2, decision 0120).
- `InvalidOperationException` is used for invalid operations in a state.
- `ArgumentException` is thrown for a shift count outside 0 to 31 (decision 0124) and for an invalid length in `new T[n]` (decision 0123).
- Declare exceptions that are not listed here, such as a timeout or an I/O failure, with `exception` (decisions 0059 and 0118).

### 16.2 Type annotation of catch (general mechanism)

The exception variable of `catch` can have a type annotation. The type must be an exception type. A `catch { ... }` that takes every exception can be written once, as the last `catch`.\
`catch (e)` without a type is the same as `catch (e: Exception)` (decision 0119). In `catch (Name)`, a name that starts with an uppercase letter or names a declared type is read as a type. A misspelled type name, such as `catch (Eception)`, is therefore a compile error and does not catch every exception.

```
try {
}
catch (e: InvalidReferenceException) {
}
catch {
    // catches all other exceptions (binds no variable)
}
finally {
}
```

<a id="exception-values"></a>

### Exception declarations and throw (decision 0059)

> <a id="exception-values-contract"></a>Implemented 2026-11-25. `exception Name [: Base] { field name: Type; ... }` declares an exception value type. Exception values are value types like structs: every exception type starts with `Message: string` and `TypeName: string`, followed by the base type's fields and then its own fields. Fields follow the struct rules (primitive, enum and struct values; references and recursive layouts are rejected), and an exception type cannot itself be a field type. Exception declarations have no methods, properties or constructors. A missing base means the built-in `Exception`; a base must be a built-in exception (Exception, SystemException, ZeroDivisionException, InvalidReferenceException, InvalidCastException, OverflowException, ArgumentException, IndexOutOfRangeException, KeyNotFoundException, FormatException, InvalidOperationException, VmException, HostException) or a declared exception. An inheritance cycle is a compile error. Values are created with literals such as `NotFound { Message: "...", code: 1, key: "k" }`; the literal must set Message and every declared field once, and TypeName is set automatically to the type name and cannot be initialized. `new` is rejected. `throw value;` throws an exception-typed value (literal, local, parameter or call result); other values are compile errors, and built-in types can be thrown the same way, for example `throw ArgumentException { Message: "bad" };`. Bare `throw;` and `as T ifnot throw` are unchanged. `catch (e: T)` for a declared type T matches when the thrown type is T or derives from it; `e` receives a copy typed as T (a derived value caught by a base type exposes only the base fields; TypeName keeps the thrown type name). Built-in catch types, including `catch (e: Exception)`, also match declared exceptions derived from them and bind `ExceptionInfo` with the thrown Message and TypeName. Declared catch types never match VM or host exceptions such as division by zero. Clauses are matched in source order. finally and replacement follow decision 0044. An uncaught exception value reaches the host as an error whose message is `TypeName: Message`. The VM adds syscalls 65 (ExceptionThrow) and 66 (CaughtExceptionValue) and accepts `exception:Name` catch descriptors; opcodes, existing syscall numbers and the AloeBC container are unchanged, but programs using these features need the updated VM. A call whose non-void result is unused is still rejected, so the example prints the result of `find`. Inner exceptions, stack traces, exception methods, propagation through async calls and Ticks (L32), direct WASM (W15) and throwing class objects are outside this subset. Decision 0082 (W15, 2026-12-05) later adds direct WASM support for synchronous try/catch/finally, throw, rethrow, user exception types, ExceptionInfo and catch bindings with the VM's type names and messages; uncaught exceptions trap.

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

### Errors in methods and Tick failure (decisions 0065 and 0088)

> <a id="async-errors-contract"></a>Decision 0088 step 5b (2026-12-08) removes class `on error`, `static on error`, Task `on error`, `CallBuffer.onError` and the `CallInfo` struct; writing one of them is a compile error. An exception thrown by a method, static method, constructor or Task method propagates to the caller, as in C#, and is caught with `try` / `catch`. An exception that escapes a Task's `run()` fails the `tick()`: `tick()` throws it to its caller, the VM records the failure (the host sees `LastTaskFailure`) and accepts the next `tick()`. Since step 5c a failed Tick keeps what was written before the exception; host side effects are not rolled back. Filter `on error` (18.2.2, decision 0068) is unchanged. Syscall 67 (CallBufferSetErrorHandler) is removed and its number stays reserved; 68–70 stay.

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

Decision 0058. Phase 1 (single file, standard-library imports) was implemented 2026-11-30 and phase 2 (multiple files, user-namespace imports, `internal`, cyclic imports, package sources, CLI source root) on 2026-12-01.

### 17.1 namespace

```
namespace app.util;

function helper(): int { return 7; }

function main(args: string[]): int {
    print(helper());            // current namespace
    print(app.util.helper());   // fully qualified name
    return 0;
}
```

- A file declares at most one `namespace`, as its first declaration. A file without it belongs to the unnamed default namespace.
- A namespace name is lowercase ASCII letters, digits and `_` segments joined by `.`. The `aloe` namespace and its sub-namespaces are reserved for the standard library.
- Existing single-file programs without `namespace` or `import` compile unchanged.

### 17.2 import

```
import aloe.log.LogLevel;             // one symbol
import aloe.log.*;                    // every public symbol directly in aloe.log (not its sub-namespaces)
import aloe.log.LogLevel as Level;    // alias
```

- Imports follow the `namespace` declaration and precede every other declaration. An import elsewhere, an unknown namespace, an unknown symbol and an aliased wildcard are compile errors.
- Name resolution order: locals (parameters and variables) → members of the same type (see 4.3.1) → the current namespace → one-symbol and alias imports → wildcard imports → the implicit `aloe` / `aloe.system`. Two different targets for the same name at one stage are a compile error.
- A fully qualified name `a.b.Name` is always usable without import. A fully qualified `aloe` / `aloe.system` name hidden by a declaration of the same name in the file is a compile error.
- The standard library is a symbol table built into the compiler: `aloe` (the ALOE\_\* constants), `aloe.system` (`print`, `tick`, `set_error_handler`, `clear_error_handler`) and `aloe.log` (`LogLevel`, `log`, `log_ex`). Names in `aloe.log` need an import or a fully qualified name; using one without either is a compile error that names the import.
- A single source (`AloeCompiler.Compile` and the REPL) can import only the standard library and its own namespace; namespaces in other files need the multi-file compilation of 17.2.1. The REPL treats each input as the default namespace: `import` inputs are kept for the session and placed before other declarations, and a `namespace` input is rejected. Every top-level declaration can be an input. An input that starts with `else`, `catch` or `finally` is rejected, because it cannot continue the statement of an earlier input: enter a whole `if` or `try` statement as one input (decision 0125). A `const` input is declared at the top level when it can be, so functions, classes and stage expressions can use it; a `const` whose value is known only at run time stays local. An input that does not end with `;` and is not a declaration or statement is an expression, and its value is printed. Each input is compiled on its own, so declarations that use names declared later, such as functions that call each other, must be entered as one input. The `write`, `close` and reads of a pipe connected to a filter must also be one input: a waiting filter cannot stay until the next input, so the input fails as a deadlock and the session needs `:reset` ([decision 0126](../decisions/0126-repl-constants-and-object-storage.md)).

<a id="module-files"></a>

### 17.2.1 Files, source roots and packages

```
// <source root>/main.aloe
import app.util.seven;

function main(args: string[]): int {
    print(seven());
    return 0;
}

// <source root>/app/util/numbers.aloe
namespace app.util;

function seven(): int { return 7; }
```

```
aloec run main.aloe [--source-root dir] [--package-root dir]...
```

- A namespace maps to a folder: `app.util` → `<root>/app/util/*.aloe` (the files directly in that folder). Every file there must declare that namespace.
- Compilation starts at the entry file and loads every namespace it reaches: imports, fully qualified names and, when the entry declares a namespace, the other files of that namespace's folder. All loaded files are compiled together into one AloeBC module; the AloeBC format and the loader are unchanged.
- Roots: the source root (default: the entry file's folder; `--source-root`) and each package root (`--package-root`, repeatable), which holds the source of a local dependency package. A namespace found under more than one root, an imported namespace without files, a missing root and a root given twice are compile errors.
- Types can be used in any declaration order and from any file (see 7.3). An imported type can be a base and the type of a field, a parameter or a result ([decision 0129](../decisions/0129-types-in-any-declaration-order.md)).
- The files of one namespace see each other's declarations without import. Imports between namespaces may be cyclic.
- Only the entry file may declare `main`. Each file must close its own braces.
- Declarations of the entry's namespace keep their names. Declarations of every other namespace get the internal name `<namespace with '_'>_<name>` (for example `app_errors_SaveFailed`), which is also the name the runtime shows (`TypeName`, `__CLASS__`, `__FUNCTION__`). Writing such an internal name directly is a compile error.
- Diagnostics and `__FILE__` use the logical path of each file: relative to its root with `/` separators; a file outside its root uses its file name.
- API: `AloeCompiler.CompileFiles(entryPath, AloeSourceOptions)`, `CompileFilesForWasm` and `CompileFilesToAloeBc`. `aloec build` and `aloec run` always compile this way, so a program without `namespace` or `import` compiles as before.

<a id="internal"></a>

### 17.2.2 internal

```
namespace lib.text;

internal function secret(): int { return 1; }
function shown(): int { return secret() + 1; }
```

- `internal` written before a top-level declaration (and before its other modifiers) limits the declaration to its package: the source root, or one package root.
- Using an `internal` declaration from another package through a one-symbol import, an alias or a fully qualified name is a compile error; a wildcard import does not bring it in.
- In a single source, `internal` is accepted and has no effect.

> <a id="explicit-this-instance-calls"></a>Explicit this method calls (2026-11-04): class instance code supports `this.method(arguments)`. Resolve an instance method in the current class with existing inheritance rules; a same-name global function cannot supply the target. Synchronous private/protected methods retain typed arguments/returns, with void statements and consumed non-void results. Public method calls run at the call site with virtual dispatch and may be values (decision 0088). Global/static code, static targets and missing instance methods reject. Calls without `this.` act the same way (decisions 0127 and 0128, see 4.3.1). Struct-this syntax, field access, readonly and getter/Tick restrictions remain. No general this reference value or runtime/bytecode change is added. See [the implementation decision](../decisions/0043-explicit-this-instance-calls.md).

### 17.3 Access modifiers and visibility

- Top-level declarations are public by default; `internal` limits one to its package (17.2.2).
- A class variable member cannot be public. External exposure uses a public property.
- An instance public property provides a getter-based synchronous Query. Class scalar properties may also declare the synchronous setter defined by decision0047.
- A public static property belongs to static context and may define both a getter and a synchronous setter.
- In `TypeName.StaticProperty`, TypeName is resolved as a type / static namespace rather than an Object.
- A public instance method callable from another Object is written as `public method ... : T`; it runs at the call site (decision 0088).
- Private / protected instance methods and static methods also run at the call site and may return values.
- Name resolution follows the rules of Chapter 4; ambiguity is a compile error.

---

<a id="ch18"></a>

## 18. Pipes & Filters

Aloe uses `pipe<T>` and `filter(...)` to compose streaming processing for servers / CLI / web apps.

### 18.1 Basics of pipe\<T>

`pipe<T>` is a stream (a reference type) that carries a sequence of elements of type `T`.\
The details of creation, connection and execution depend on the implementation; the observable meaning is an ordered sequence of elements.

- A pipe carries zero or more elements.
- The order of the elements is kept (they are observed in the order they were written).
- A pipe can be completed. No element arrives after completion.
- Errors are expressed with Result (see 18.2).

### 18.1.1 Overview of filter

A `filter` is a processing unit that takes a pipe as input and returns a pipe with the results.\
Filters are connected into a pipeline and form a data flow.

```
filter Upper {
    in: pipe<string>;
    out: pipe<Result<string>>;
    bound(input, output) {
        // process each element of input and write to output (see 18.2)
    }
}
```

### 18.2 Result\<T> and ROP principle

- **A filter's output is a pipe of Results (`out: pipe<Result<T>>`).** The bound keeps its form `bound(input, output)` and returns nothing.
- `output.write(value)` writes a `T` value as `Ok(value)`, and `output.write(Result.Err(error))` writes a failure. A `Result<T>` value is written as is.
- The bound has no implicit behavior. Exceptions propagate by the ordinary rules and are not caught or continued automatically. To turn each element's failure into a value and keep going, write try/catch inside the bound.
- Normal functions/methods have free return types; they may throw exceptions on failure (per their own contract).
- Existing standard filters and user filters whose output is `pipe<T>` (not Result) keep working. Standard filters do not accept `pipe<Result<T>>` (a type mismatch compile error).
- producer / consumer do not exist in the current language yet. If introduced, they follow the filter rules.

<a id="result-error-model"></a>

#### 18.2.1 Result\<T> and Error (failure information)

`Result<T>` is a built-in value type that holds either a success (Ok) or a failure (Err).\
The content of a failure (Err) is the built-in value type `Error`.

##### 18.2.1.1 Meaning of Result\<T> (sum type)

- `Result<T>` is in exactly one state: **Ok(value: T)** or **Err(error: Error)**.
- `IsOk: bool` tests the state, and `Value: T` and `Error: Error` extract its content. Extracting in the wrong state (for example Error from an Ok) throws `InvalidOperationException`.
- Create values with `Result.Ok(value)` and `Result.Err(error)`. Where the type is known (a declared variable, a parameter, a return value, a pipe write), `Result.Ok` uses that type; otherwise it infers `T` from the value. `Result.Err` can be written only where the type is known (otherwise a compile error).
- `T` is int, byte, char, float, decimal, bool, string, an enum or a struct; Results cannot be nested. `Result<T>` can be the element of `pipe<Result<T>>`.
- Its fields are read-only, and assigning them is a compile error. Create a new value with `Result.Ok` / `Result.Err`.
- A type named `Result` declared in the source takes precedence (compatibility with existing sources).
- The internal representation of `Result<T>` is implementation-defined, but the meaning above is fixed as observable behavior.

##### 18.2.1.2 Error (failure content)

`Error` is a built-in value type (struct) that describes a failure, with these fields:

- `code: string` ... the error code. **Code systems are defined per domain** (there is no unified enum).
- `message: string` ... the error message. **Required** (omitting it in a literal is a compile error; `code` is also required).
- `cause: ExceptionInfo` ... the `Message` and `TypeName` of the causing exception. It may be omitted when there is no exception, and then each item is an empty string. A literal accepts an exception value directly (`cause: e`).
- `filter: string` ... the fully qualified name of the failed filter (decision 0058; just the filter name in the default namespace).
- `stage: int` ... the position of that filter in the pipeline statement (the first stage is 1).

<!-- -->

- Programmers cannot set `filter` and `stage` (setting them in a literal or assigning them is a compile error). The VM sets them when the failure is first written to a Result pipe: a filter writing to its own output records that filter and stage; a write outside a filter (main and so on) records an empty string and 0.
- Failures passed through, and failures rewritten by a filter with `in: pipe<Result<T>>`, keep their `filter` / `stage` (when the same filter runs in two stages, the failing stage remains).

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

##### 18.2.1.3 Required cause (when an exception becomes an Err)

- **When an exception is caught and converted to an Err, `cause` must be set.**
- This guarantees that failures caused by exceptions do not lose their cause. The automatic conversion at the boundary (18.2.2) always sets `cause`.

##### 18.2.1.4 Error codes are defined per domain

- Error codes are `string` values and may be defined as constants per domain (namespace / module / library).
- Examples: `"std.parse.format"`, `"net.http.timeout"`.
- Result has no unified code system; the meaning of a code follows the specification of its defining domain.
- `aloe.filter.exception` is used by the automatic conversion at the boundary (18.2.2).

<a id="filter-on-error"></a>

#### 18.2.2 Filter on error (conversion at the boundary)

- A filter whose out is `pipe<Result<T>>` may declare several `on error (e: ExceptionType): Error { ... }` handlers after its bound (a compile error in other filters).
- When an exception leaves the bound, the handlers are matched in source order like catch clauses, and the `Error` returned by the first match is used.
- When none matches or none is declared, the exception is converted automatically to `Error { code: "aloe.filter.exception", message: e.Message, cause: e }`. An exception raised inside `on error` is also converted automatically.
- That one Err is written to the output (waiting for room when the output is full), the output is closed and the filter ends. Later input is not processed.

<a id="result-pass-through"></a>

#### 18.2.3 Failure pass-through (the ROP rail)

- When a filter declared with `in: pipe<T>` follows a `pipe<Result<T>>`, failures (Err) do not enter its bound. The VM takes them at the filter entry and passes them straight to the filter's output; the bound receives only the `T` inside each Ok. Such a filter's out must be `pipe<Result<U>>` (a compile error otherwise).
- Pass-through happens when the bound reads its next value. Filters that handle one item at a time keep the input order; filters that accumulate before writing may output failures first.
- A filter that also wants failures declares its input as `in: pipe<Result<T>>`. Only then do both Ok and Err values enter it.
- The final destination of a pipeline must have the same type as the last filter's out; connecting `pipe<Result<T>>` to `pipe<T>` is a compile error (failures cannot disappear silently).
- Inside the bound, foreach and other reads never skip Err values implicitly (only values of the declared `in` type arrive).
- Direct WASM supports Result / Error with the VM's results (decision 0093).

```
// Validate: in pipe<int>, out pipe<Result<int>>
// Double:   in pipe<int>, out pipe<Result<int>>
source | filter(Validate) |: Double | results;   // results: pipe<Result<int>>
foreach (r in results) {
    if (r.IsOk) { print(r.Value); }
    else { print(r.Error.code); print(r.Error.filter); print(r.Error.stage); }
}
```

### 18.7 Template map for collections

Prohibited uses of template map are compile errors whenever statically detectable.

---

<a id="ch19"></a>

## 19. Object / lock / Tick Runtime Model

Each Aloe class Object owns its Mutable State. State-change requests from another Object are received through **public methods**, which run at the call site (decision 0088). A change is visible at once; there is no Volatile State (step 5c).

> <a id="lock-model-status"></a>Decision 0083 (accepted 2026-12-05) replaced the earlier model of this chapter (Volatile State / CallBuffer / Tick Commit) with lock-based synchronization. The migration is complete. Sections 19.14–19.25 are the current specification. Among sections 19.1–19.13, those marked "removed by decision 0088" are records of the removed model. The steps were: lock, guarded, own and owners (step 3); reference counting and safepoints (step 4); removal of the earlier model (step 5); direct WASM (step 6). Each step has its own decision record.

> <a id="lock-step5b-status"></a>Implementation status (decision 0088, step 5b, 2026-12-08): `async`, the CallBuffer, Tick Quiescence, the async CallGraph check (19.5), the Task notification queue and the three `on error` forms are removed. Sections 19.3, 19.5, 19.6 and 19.11 are kept only as records of the removed model. `tick()` calls `run()` of each running Task once, in source order (task type, then slot); an exception that escapes `run()` fails the `tick()`. A call to a Task method from outside the Task (a notification) runs at the call site, even while the Task is stopped. Volatile / Committed State and Tick Commit (19.2) were removed in step 5c.

> <a id="lock-step5c-status"></a>Implementation status (decision 0088, step 5c, 2026-12-08): Volatile State, Committed State and Tick Commit are removed. A write to an instance field, a static field, an array, List, Set or Map element, or a reference slot is visible at once to every reader. A property query (a getter called from other code) reads the current state; a getter can write under the same rules as a method (decision 0124). `tick()` calls `run()` of the running Tasks and then frees unreachable objects (decision 0087); it commits nothing. A failed `tick()` keeps the writes made before the exception.

> <a id="lock-step3a-status"></a>Implementation status (decision 0084, step 3a, 2026-12-06): the reference VM and the AloeBC compiler implement the `lock` statement, `guarded field`, `guarded method`, `own` blocks with the `.name` short form, `owners`, the visibility rules of 19.20 and the errors of 19.24. `lock`, `own`, `owners` and `guarded` are reserved words. A field of another object read or written inside `own` or `lock` is read or written directly, with its current value (step 5c). A guarded method can only be a synchronous private or protected instance method, so it is called as `this.m()` inside `lock(this)` or another guarded method; a locked or owned variable cannot be reassigned inside its block. Lock targets are class instances, arrays, Lists, Sets, Maps and Tasks; a deleted or invalid reference raises InvalidReferenceException. Direct WASM supports these constructs since step 6 ([decision 0089](#wasm-class-objects)). Step 3b (2026-12-07) adds the warnings of 19.24 (see [the step 3b note](#lock-step3b-status)). Guarded function types (19.18) were added by decision 0094 ([status note](#guarded-function-types-status)).

### 19.1 Object ownership and state visibility

- Only an Object itself may modify its member variables.
- Another Object reads state through public properties and requests changes through public methods.
- Another Object cannot directly read or write a class member variable.
- Every reader observes the current state; a write is visible at once (decision 0088).

### 19.2 Volatile State and Tick Commit (removed by decision 0088)

**Removed in step 5c.** A write is visible at once and `tick()` commits nothing. The list below records the removed model.

- Member-variable changes do not modify Committed State directly during a Tick; they update Volatile State.
- Semantically the Object has a Volatile State, but an implementation may store only Dirty Member + Volatile Value using lazy copy.
- At Tick end, Volatile → Committed is performed; afterward Volatile State is discarded or reset.
- The previous field-change TaskChangeBuffer / Change Record model (SET / ADD / SUB, etc.) is removed.

### 19.3 Instance / Static CallBuffer (removed by decision 0088)

**Removed in step 5b.** There is no CallBuffer: a public method call runs at the call site. The text below records the removed model.

> <a id="single-callbuffer"></a>Decision 0065: the VM has a single CallBuffer. Public async calls to the same Object run one at a time in queued order, public static async calls to the same type run one at a time in queued order, calls to different Objects and types may run in parallel in no fixed order, and a Tick continues until the CallBuffer is empty, including calls queued during the Tick. "Instance CallBuffer" and "Static CallBuffer" below describe these two ordering guarantees, not separate buffers.

- Each Object has an Instance CallBuffer. A public async method call from another Object is enqueued rather than executed immediately.
- Appending to CallBuffer is mutually exclusive, and entries execute in recorded order.
- The C# reference VM serializes calls for the same target Object and synchronizes Heap operations. Different Objects may run concurrently and their order is not deterministic; accesses through shared Object references require an ownership discipline that the prototype does not enforce.
- A public static async method uses a Static CallBuffer owned by its class / type and is executed before the current Tick ends, including calls enqueued while draining.

### 19.4 self calls and synchronous calls

- Every call, including a call to another Object, runs synchronously at the call site (decision 0088).
- Instance methods of every visibility, ordinary functions, and static methods may return values.
- A Host-state synchronous static Query such as Keyboard.isDown may be provided. Host APIs run at the call site, and each API documents its safety under concurrent calls (decision 0067).

> <a id="lock-step5a-status"></a>Implementation status (decision 0088, steps 5a and 5b, 2026-12-08): public instance methods, static methods, interface and trait methods, and `virtual` / `override` methods run at the call site, like private methods, and may return values; their parameter and result types follow the private method rules (objects, arrays, enums and structs included). A call through a variable of a class, interface or trait type picks the implementation of the runtime class. Step 5b removed `async`, so every method call is synchronous.

### 19.5 async CallGraph (removed by decision 0088)

**Removed in step 5b.** Recursion is allowed as in C#. The list below records the removed check.

- Public async instance methods and public static async methods participate in CallGraph analysis.
- An async-to-async call adds an edge.
- Self cycles, two-node cycles, and cycles of any larger size are compile errors.
- For interface / virtual / override dynamic dispatch, all statically reachable call targets are included.
- SCC or an equivalent algorithm may be used; validation may be repeated at final link time.

### 19.6 Tick Quiescence (removed by decision 0088)

**Removed in step 5b.** With no CallBuffer there is nothing to drain. The text below records the removed model.

Async Calls enqueued during Tick processing are also processed in the same Tick.

```
Running async method count == 0
AND
all Instance CallBuffers == empty
AND
all Static CallBuffers == empty
AND
Scheduler pending work == 0
```

- The state above is Tick Quiescence.
- Ordinary CallBuffer entries are not carried into the next Tick.
- If a new Call is added during the Tick, Quiescence has not been reached.

### 19.7 tick() processing order

```
tick()
  ↓
run() of each running Task, once, in source order (decision 0088)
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

### 19.7.1 Explicit GC control

- `GC.debug` is a runtime-provided read/write `public static property<bool>`. `GC.debug = true;` enables GC diagnostic logging and `false` disables it. Its current value can also be read, for example `var enabled = GC.debug;`. It is independent of VM instruction tracing.
- GC diagnostics may include per-work `elapsedMs` and memory metrics (`heapUsedBytes` / `heapReservedBytes`, plus `managedBytes` when available). They may also include separate phase timings for ReferenceGraph / Plan / Sweep / Move / FreeBlock and a total. When GC debug was enabled at least once during the run, the Runtime may emit a `[PERF] Program end` summary containing program execution time and cumulative GC time.
- A REPL may route GC diagnostic output to the current session output, so GC phase logs can be inspected interactively after `GC.debug = true;` followed by `GC.require()` / `GC.finish()`.
- `GC.require()` refreshes Runtime Temporary References at a safe point and advances one normal budgeted GC Plan / Sweep / Move / FreeBlock unit.
- `GC.finish()` synchronously advances GC until the currently requested unfinished GC cycle completes. If there is no active GC Plan, it returns without doing work and does not create a new Plan. Reclaimability is determined by the same rules as `GC.require()`.
- The VM may request automatic GC at safe execution points; normal programs are not required to call the explicit API for memory reclamation.
- `tick()` is responsible for committing reference state, not for GC Plan / Sweep / Move / FreeBlock.

VM Tick is separate from a Game Render Frame, VSYNC, Renderer, or GPU.

### 19.8 Object Reference members

- A class member may hold an Object Reference.
- A replaced reference is visible at once too (decision 0088). 19.9 and 19.10 decide the lifetime of the Object it referred to before.

### 19.9 Reference Counting and Reference Groups

- Reference Counting is the basic lifetime mechanism for Object References.
- An SCC in the Object Reference Graph is a Reference Group and receives a unique Group Handle.
- References between Objects inside the same Group do not count as External References keeping the Group alive.
- References entering a Group member from outside the Group are Group External References; a Group with External Reference Count 0 becomes a destruction candidate.
- New edges may merge Groups and removed edges may split Groups; graph maintenance is normally concentrated at Tick boundaries.
- An Object / Group whose reference-typed members changed may be marked Reference Dirty and prioritized for local re-analysis.

### 19.10 Destruction Candidates and Runtime Temporary References

- An Object / Reference Group whose Reference Count reaches 0 is not freed immediately; it is marked as a Destruction Candidate and destroyed after safety checks during Tick-end processing.
- Object References on the VM stack and running method arguments are Runtime Temporary References considered by lifetime calculation.
- Weak References are not part of the initial specification.

### 19.11 async return model (removed by decision 0088)

**Removed in step 5b.** Methods return values as in C#. The paragraph below records the removed model.

An async call is a pure fire-and-forget Command. Aloe does not introduce Future, Promise, Task\<T>, await, or async return values. Decision 0064 confirms this as the contract: instance, static, interface and Task async methods return `void`; results flow through properties or explicit async call-backs, and value-returning async declarations or async calls used as values are compile errors. Values are obtained from Objects through synchronous Queries such as public properties.

### 19.12 Issues that were open

No issue of this list is open any more.

- Property getters: they follow the same rules as methods (decision 0124, see 7.1.1).
- Host APIs: they run at the call site. Their side effects are not delayed, and a failed `tick()` does not undo them. Each API documents its safety under concurrent calls (decision 0067).
- Constructors: `this` may be passed on before the constructor ends (decision 0124, see 7.1.5).
- Exceptions: an exception propagates to the caller; one that escapes the `run()` of a Task fails the `tick()`. There is no CallBuffer (decision 0088).
- Repeatable execution: `tick()` runs the Tasks one at a time, by the declaration order of their types and then by their slots, so the same input gives the same order (decisions 0088 and 0090). Results of Host APIs, the time and `shuffle` can differ between runs. Recording and replaying input is outside the scope of 1.0 (decision 0124).
- Visibility during a tick: every write is visible at once, so there is no delay of one tick and no phase (decision 0088).
- Tasks created during a tick: `tick()` uses the list of Tasks made at its start, so a new Task runs from the next `tick()` (decision 0090).
- How the Reference Graph is traversed and how its groups are computed is a matter of the implementation, not a rule of the language.

### 19.13 Core model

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
return to main()
```

<a id="lock-model"></a>

### 19.14 lock model: principles (decision 0083)

- Synchronization uses only `lock`. Volatile State / Committed State, the CallBuffer, Tick Commit and forced commit have been removed (decision 0088).
- `lock` has the same meaning as in C#: it only gives mutual exclusion per object. It carries no write permission and no change marks. Problems that also occur in C# (deadlocks, races with code that takes no lock) are accepted by the language.
- The VM keeps as little bookkeeping as possible. Whatever the compiler can detect statically is a compile error or a warning; there is no runtime check for these rules.
- Method calls run immediately at the call site, as in C#. There is no queued (async) method call.

<a id="lock-statement"></a>

### 19.15 lock statement

```
lock (account) {
    account.balance = account.balance - amount;
}
```

- `lock(x) { ... }` locks the instance referenced by `x` exclusively. Locking a value type (a struct or `T[N]`) is a compile error.
- Re-entry from the same context does not wait.
- Leaving the block by an exception releases the lock. Writes made inside the block are not undone.
- The VM creates the lock bookkeeping of an object the first time it is locked.
- There is no multi-target form `lock(a, b)`; nest the statements as in C#.
- Inside `lock(a) { ... }`, `a` counts as owned (19.19).
- Calling `tick()` while holding a lock is a compile error.
- Nested locks taken in the opposite order somewhere else produce a warning.

<a id="lock-reads-writes"></a>

### 19.16 Reads and writes without a lock

- A read without a lock reads the value at that moment. Several fields are not guaranteed to be seen consistently unless a lock is held.
- Values of 64 bits or less and references are never seen half-written. `decimal` and struct values may be seen half-written (as in C#).
- Reading a `guarded` `decimal` or struct field outside a lock produces a warning.

<a id="guarded"></a>

### 19.17 guarded fields and guarded methods

```
class Account {
    guarded field balance: int;

    guarded method withdraw(amount: int): void {
        this.balance = this.balance - amount;   // allowed: the caller holds lock(this)
    }
}

lock (account) {
    account.withdraw(10);             // allowed: inside lock(account)
}
account.withdraw(10);                 // compile error: no lock(account)
```

- A field marked `guarded` can be written only where the lock is held: inside `lock(x) { }` on the same variable, and inside a `guarded method` (fields of `this`). Any other write is a compile error. Fields without `guarded` can be written without a lock, as in C#.
- A write whose target the compiler cannot prove to be the locked variable (for example through another name, as in `lock(a) { b.f = 1; }`) is a compile error.
- Writes to `this` inside a constructor need no lock, because the object is not yet visible to others.
- `guarded` does not cover writes to elements of an array field (`this.items[0] = 1`).
- `guarded readonly field` is a compile error: a readonly field can only be written in the constructor, so guarded has no meaning there.
- A `guarded method` states that its caller holds `lock(this)`. Inside it, guarded fields of `this` can be written without a lock statement.
- `x.m()` for a guarded method can be called only inside `lock(x)`, or as `this.m()` inside another guarded method. Other calls are compile errors. The same applies to `m()` without `this.` (decision 0128).
- Taking `lock(this)` again inside a guarded method is re-entry and produces a warning.
- An override and an interface implementation must match the base member in whether it is guarded.

<a id="guarded-function-types"></a>

### 19.18 guarded function types

```
class Player {
    guarded field hp: int;
    guarded field onTick: () -> guarded void;
}

lock (player) {
    player.onTick();   // inside the function, this is player
}
```

- A function type can be marked `guarded`. A value of such a type can be called only in the form `x.f()`, inside `lock(x)` or inside a guarded method (on `this`).
- Inside a guarded function, `this` is the owner `x` at the time of the call, not the place where the function was made (like a JavaScript `function`). The lock target and `this` therefore always match.
- The `this` of the place where the function was made cannot be used inside it; give it a name first, as in `let self = this;`.
- A call without an owner (`let f = a.onTick; f();`) is a compile error. Inside a guarded function, writing a guarded field of anything other than `this` is a compile error unless the function takes `lock(b)` itself.
- A non-guarded function can be assigned to a guarded function type; the opposite is a compile error.
- The body of a non-guarded lambda does not inherit the enclosing lock.

> <a id="guarded-function-types-status"></a>Implementation status (decision 0094 part 2, 2026-12-16): the reference VM and the AloeBC compiler implement guarded function types. A guarded lambda is written `guarded (x: T) => ...` and only where it is assigned to a field of a guarded function type (assignment or field initializer); inside it `this` has the type of the class that declares the field (user decision 2026-12-16) and is the owner at the call. A guarded function value is called as `x.f(...)` inside `lock (x)`, or `this.f(...)` inside a guarded method, a guarded lambda or `lock (this)`; `own (x)` is not enough. Reading it into a local is allowed, calling it without an owner is a compile error. A non-guarded function value of the same signature can be stored in a guarded function type. The VM passes the owner with the syscall `FunctionValueCallWithOwner` (89). Direct WASM supports guarded function types too (decision 0094 part 3).

<a id="own-owners"></a>

### 19.19 own blocks and owners

```
class Player owners Enemy, GameManager {
    field hp: int;
}

class Enemy {
    method attack(target: Player): void {
        own (target) {
            .hp = .hp - 10;   // short form, the same as target.hp
        }
    }
}
```

- `own(x) { ... }` declares on the using side "from here this code touches this object". It has a compile-time meaning only; the VM does nothing for it.
- Reading or writing a field of another object is allowed only inside an own block; outside it is a compile error. `this` needs no own block. Inside `lock(a) { ... }`, `a` counts as owned.
- Inside an own block, member names can be written in the short form `.hp`, as with `with`. If several targets make the short form ambiguous, it is a compile error.
- The classes that may own a class are listed in that class's declaration with `owners`, and the compiler checks them. `owners` only grants own permission and has nothing to do with object lifetime.
- Classes in the same package can own each other without being listed in `owners`.
- A class outside the package is written in `owners` by its namespace-qualified name. An interface can also be listed; then every class implementing it can own the class. Listing an interface from another package produces a warning.

<a id="lock-visibility"></a>

### 19.20 Visibility

- `public field` stays a compile error.
- A `private field` can be used only through `this`; owning the object does not give access to it.
- A field without a visibility keyword can be read and written inside an own block by the classes that may own the object (classes listed in `owners` and classes of the same package).
- Method visibility stays public / protected / private / internal, and calling a method needs no own block. Since the CallBuffer is removed, the call runs immediately, as in C#.
- `main` belongs to the package it is written in: it can own classes of the same package and cannot own classes of other packages.

<a id="lock-tasks-tick"></a>

### 19.21 Tasks, tick() and safepoints

- A Task can keep running across Ticks, like a C# thread or Task.
- `tick()` is a safepoint. It only does work such as freeing objects that are no longer needed (19.22).
- The compiler inserts the safepoint checks at loop heads and at function calls.
- A parallel `map` does not lock the elements automatically (as C# `Parallel.ForEach`).
- Host synchronous queries (VM spec 8.15) stay. Whether a query returns the same value throughout one Tick (for example the value at the start of the frame) is not guaranteed by the VM; the library that provides the method defines it.

<a id="lock-memory-safety"></a>

### 19.22 Memory safety and lifetime

- Memory safety is strict. The VM marks objects that are no longer needed, and accessing a marked object or freed storage always raises `InvalidReferenceException`.
- Only references held in fields, array elements and globals are reference-counted. Assigning to locals, arguments and temporaries and calling functions does not change counts (deferred reference counting).
- An object whose count reaches 0 goes into a candidate table. At a safepoint the VM scans the reference-typed slots of every Task stack (the compiler emits the slot maps) and frees only the candidates that nothing refers to. If the candidate table is empty, the scan is skipped.
- If a field is overwritten by a racing write without a lock just after its value was loaded into a local, the stack scan still finds the local, so the object stays alive.
- A reference is a pair of a table index and a generation number. Freeing an entry advances its generation, and every access compares the generation. A freed entry is reused only after the safepoint. Where the compiler proves the same reference was checked just before, the comparison may be skipped.
- The language has no raw pointers, no weak references and no explicit free.
- Direct WASM relies on WasmGC references, which never dangle, so it needs no generation check.

<a id="lock-arrays"></a>

### 19.23 Arrays

- `new T[n]` and `Array.fill` are described in [chapter 10](#new-array) (decision 0123).
- No working copies are used; elements stay contiguous (VM spec 2.4).

The following are added after 1.0 (adopted by decision 0083, postponed by decision 0118).

- `immutable T[]` is an array type whose elements cannot be changed. `arr.freeze()` makes such a copy, which several Tasks can share without a lock. The word differs from `readonly field` to avoid confusion.
- Rectangular arrays `T[,]` store their elements contiguously.
- `T[N]` has no size limit; a single value larger than 64 KiB produces a warning.
- `default` means `default(T)`, as in C#.

<a id="lock-diagnostics"></a>

### 19.24 Compiler diagnostics of the lock model

| Kind | Case |
| --- | --- |
| Error | lock on a value type (struct, `T[N]`) |
| Error | `tick()` while holding a lock |
| Error | write to a readonly field outside the constructor; `guarded readonly field` |
| Error | write to a guarded field outside a lock on the same variable or a guarded method, including writes through another name |
| Error | call of a guarded method or guarded function value without the lock; guarded function value called without an owner |
| Error | access to another object's field outside an own block; own by a class that is not allowed; ambiguous short form |
| Error | override or interface implementation that differs in guarded; guarded function assigned to a non-guarded function type |
| Warning | nested locks in the opposite order somewhere else; `lock(this)` inside a guarded method |
| Warning | read of a guarded `decimal` or struct field outside a lock |
| Warning | interface of another package listed in `owners`; single value larger than 64 KiB |

> <a id="lock-step3b-status"></a>Implementation status (decision 0084, step 3b, 2026-12-07): the compiler reports four of the warning rows. Warnings do not stop compilation; `AloeCompiler.Warnings` lists them after each compilation (code, message, location) and `aloec build` / `aloec run` print them to standard error. `lock-order`: lock targets are compared by their static type (class name, array type and so on; user decision 2026-12-07), so nesting B inside A in one place and A inside B in another place, in any function of the program, warns at the second place; nested locks on the same type are not compared. `lock-this-in-guarded`: `lock (this)` in a guarded method. `guarded-torn-read`: reading a guarded `decimal` or struct field outside `lock` on the same variable, except in a guarded method or a constructor reading `this`. `owners-foreign-interface`: an interface of another package listed in `owners`. Not implemented: the 64 KiB single-value warning, and the guarded function type checks, because the language does not have function types or lambdas yet.

<a id="lock-open-issues"></a>

### 19.25 Open issues of the lock model

1. The `|>` operator: decided by decision 0095 (15.4).
2. Task notifications and the handling of `on error` after the CallBuffer is removed: decided by decision 0088 (notifications run at the call site; every `on error` form except the filter's is removed).
3. How `GC.require()` / `GC.finish()` relate to safepoints: decided in migration step 4.

---

<a id="editor-notes"></a>

## Appendix: Editing policy for generative AI (not part of the spec)

> **Shared editing policy for Aloe Language Spec / AloeVM Spec:**\
> ・This document and the AloeVM spec are operated under the same editing policy.\
> ・The Japanese and English versions must always match in meaning (chapter structure, headings, and content); do not simplify/extend only one side.\
> ・`edit-version` is shared between Japanese and English versions and is incremented by +1 only when the spec body (including samples) changes. Do not decrement or roll back.\
> ・`edit-date` must always be the Asia/Tokyo current time at the moment of applying edits, in ISO 8601 format (YYYY-MM-DDThh:mm:ss+09:00). Do not guess or use other time zones.\
> ・Do not modify unrelated parts. Even if the meaning is the same, do not rewrite variable names, method names, or wording “for improvement.”\
> ・If you want to add new specs or change meanings of existing specs, consult the user and obtain agreement before applying.\
> ・Always treat the last full text provided by the user as the canonical text, and apply only minimal diffs to that version.\
> ・If you cannot reproduce the last text or are unsure which version is the latest, stop editing and ask the user.\
> ・Do not use emoji or non-standard glyphs in the document. Japanese characters must be limited to JIS Level 1 and Level 2.

> <a id="direct-return-flow"></a>Same-type primitive direct returns (2026-11-03): the independent nonthrowing try proof recognizes a parenthesized or direct local/parameter read whose lexical type exactly matches the function return type (int, bool, byte, char, float, decimal or string), and same-kind char/string literals. Safe aliases and lexical shadows use the speculative type map; scope bindings do not escape. This removes unreachable catch writes without introducing value propagation. Boxing, unboxing, indexing, members, unknown calls, implicit conversions and variable arithmetic remain conservative. Existing finite constant arithmetic return analysis and ordinary byte/literal/type validation are unchanged; an empty arithmetic failure set is not a general nonthrowing proof.

> <a id="foreach-binding-return-flow"></a>Primitive foreach binding-return refinement (2026-11-03): the loop invariant proof may use the element kind of an already declared local or parameter array when the header is exactly foreach(name in arrayLocal). The supported element kinds are int, bool, byte, char, float, decimal and string. The source is resolved in the parsed outer lexical scope before the body binding shadows any name; only that binding receives the element type for speculative nonthrowing try proofs. Lexical copies, aliases and expired inner shadows retain their existing rules. This can exclude unreachable catches around same-kind direct returns while preserving zero-iteration exhaustion and actual break/continue exits. Function-call, member, index and other header expressions, maps, sets, tuples and nested/nominal/unknown element kinds remain conservative in this array proof; primitive pipe bindings are covered below. No value propagation, array bounds proof, boxing/unboxing guarantee, runtime or bytecode change is added.

> <a id="pipe-foreach-return-flow"></a>Primitive pipe foreach binding-return refinement (2026-11-03): the same lexical loop proof accepts a direct local or parameter pipe source whose existing declared element kind is int, bool, byte, decimal or string. Only the bound element type is supplied to the independent nonthrowing try proof; direct same-kind reads and proven aliases can exclude unreachable body catches. Empty-input exhaustion, actual break and continue states, and lexical source/binding shadows remain distinct. Pipe reads, waits, header expressions and preceding operations are not thereby proven nonthrowing or nonblocking; outer catches remain conservative. Struct, string[] and map elements remain outside this primitive proof. No new pipe type, conversion, constant-value propagation, runtime scheduling change or bytecode change is added.

> <a id="collection-foreach-return-flow"></a>Collection foreach binding-return refinement (2026-11-04): the direct declared-source proof now also covers homogeneous sets and tuples, and Map single-key or paired key/value foreach bindings. The key and value are classified independently; only int, bool, byte, char, float, decimal and string bindings seed the existing independent nonthrowing proof. Resolve the source before either body binding shadows its name. Same-kind direct returns and aliases may exclude unreachable body catches, while empty exhaustion and live break/continue writes retain their existing joins. Enum, class/interface, object, nested and unknown bindings remain conservative, as do function-call, parenthesized, member and indexed source expressions. A proven body return does not prove the foreach header, collection access or an enclosing catch nonthrowing. No collection type, value propagation, runtime, syscall or bytecode contract changes. This extends the earlier array/pipe notes only within these declared collection bindings.

> <a id="parenthesized-foreach-return-flow"></a>Parenthesized collection-source refinement (2026-11-04): balanced grouping parentheses around a single declared array, set, homogeneous tuple or Map local/parameter preserve its existing primitive foreach binding-return contract. Unwrap only parentheses spanning the complete source expression, then require one identifier. Nested grouping, empty sources, parameters and map value bindings that shadow the source name retain ordinary lexical rules. Calls, members, indexes and other compound source expressions remain conservative even inside parentheses. This does not prove the header or outer catch nonthrowing. The existing direct-only pipe foreach grammar is unchanged. No runtime, value propagation, syscall or bytecode contract changes.

> <a id="catch-exception-info-bindings"></a>Decision0049: catch (error: Exception), using any existing supported catch type name, binds a handler-local ExceptionInfo struct snapshot with Message: string and TypeName: string (original CLR simple name). Existing bare/type-only catches remain unchanged. Ordinary construction, copying, passing, returning, reassignment and field edits use struct value semantics; they do not change the original exception used by throw;. The binding shadows an outer local only within its handler. The existing synchronous free functions, class constructors and methods/getters/setters are supported; throw expressions, custom exception hierarchies and direct WASM remain outside this subset. ExceptionInfo is a reserved built-in type name. Bound handlers are conservatively unknown in speculative exception-flow proofs. The appended builtin syscall52 requires the updated VM; existing syscall IDs and bytecode encoding stay unchanged. See decision0049. Decision 0082 (W15, 2026-12-05) later adds direct WASM support for synchronous try/catch/finally, throw, rethrow, user exception types, ExceptionInfo and catch bindings with the VM's type names and messages; uncaught exceptions trap.

> <a id="task-declaration-front-end"></a>Earlier front-end milestone (Task source lowering and direct-WASM Tasks came later; see the later notes and decision 0090): Task declaration front end (2026-11-13), under decisions0050/0051: task is a reserved keyword. The compiler reads top-level Task declarations, scalar/declared-class/object field and parameter signatures, constructor and void method headers, and balanced body ranges. It rejects duplicate/reserved names, Task-valued signatures, collections, unsupported members/modifiers and invalid run headers. One argument-free void run is required. This stage does not bind member bodies, resolve Task calls or emit executable Task bytecode. Compile and CompileForWasm explicitly reject recognized Task programs with an execution-lowering-not-implemented diagnostic; Tasks cannot yet run. Existing Object execution, VM/syscall layout and bytecode format are unchanged. Initial handle-transfer/effect checks, lifecycle, pools, scheduler and exception integration remain to be implemented. Identifiers named task now require renaming; task text inside strings/comments is unaffected.

> <a id="task-pool-foundation"></a>Pool-foundation milestone (superseded for scheduling by the next note): Task pool foundation (2026-11-13), under decision0051: the reference VM now has internal per-type chunk storage with a default128 slots and configurable per-type capacities, flattened field storage, stable non-reused positive int64 identities, LIFO inactive-slot reuse and deletion guards. Active deleted entries retain storage/ordinary Object roots until the last entry exits. Running-target snapshots contain identities in type-registration/slot order; they do not themselves execute run. Ordinary Object fields held by Tasks participate in VM temporary roots, preserving shared Objects and reference groups. Full runtime reset clears Task instances without restarting identities; preserved submissions retain them. This is internal infrastructure only: source Task lowering, constructor execution, nominal class-field binding, notification queues, Scheduler and self-delete/finally unwinding are not implemented. Source Task programs still receive the explicit lowering-not-implemented compile error. No Task VM value kind, syscall/opcode ID or AloeBC format is added by this step. Managed scalar/string payload boxing is unchanged; no zero-allocation or speedup claim is made.

> <a id="task-scheduler-foundation"></a>Earlier scheduler milestone (the current Task model is decision 0088 step 5b and section 19): the internal Task scheduler then snapshots all live Task identities, Running eligibility and pending notifications at Tick entry. In type/slot order it invokes captured FIFO notifications even for Stopped Tasks, then at most one captured run. New notifications/Tasks wait until the next Tick; start/stop preserve the current snapshot and delete immediately skips later work. Active entries defer slot reuse through cleanup. This phase has internal C# entry bindings only: source Task bodies, construction, self-call identity/effect analysis and self-delete bytecode unwinding are not yet implemented. Valid task source still fails with an explicit execution-lowering-not-implemented error.

> <a id="task-value-bridge"></a>Earlier value milestone (Task source lowering came later): Task values have VM-local kind11, separate from numeric values and ordinary Object handles. Low-level bytecode operations53..59 allocate an unconstructed Stopped slot of an internally registered type, read/write fields, start/stop, delete and require a live Task. Locals may retain/copy the identity, but deletion/reset invalidates all aliases without reviving them after LIFO reuse. These are runtime building blocks, not source new/constructor execution: Task body binding/lowering, registration from source, invocation/effect checks and self-delete unwind remain pending. Valid Task source still reports execution lowering not implemented. No new source syntax or direct-WASM Task support is enabled.

> <a id="task-bytecode-entries"></a>Earlier bytecode milestone: Task bytecode can now carry ordered layouts and constructor/method bindings, with automatic VM registration. TaskConstruct60 evaluates validated explicit arguments, creates a Stopped instance and runs its constructor synchronously; failures release its slot/roots without rolling back shared Object effects or queued Object work. TaskInvoke61 queues external notifications and executes runtime-identical self receivers synchronously, including local aliases. Task entries use existing catch/rethrow/finally bytecode, restore caller execution/exception state before propagating synchronous failures, retain parent-frame Object roots and honor cooperative host halt. Source task body binding/code generation and direct async-effect checking remain pending: Task source still explicitly fails compilation. Self-delete unwinding is not implemented and is explicitly rejected before invalidation; do not treat this internal bytecode stage as complete Task language support.

> <a id="task-source-subset"></a>Earlier implementation milestone: Initial Task source lowering is enabled: task declarations emit ordered module layouts and constructor/method bindings; new, scalar/ordinary Object fields, synchronous construction, local handle copies, start/stop, notifications and scheduler-only run use Task VM operations. Task handles remain distinct from Objects and cannot be passed to declared parameters/returns/fields/collections or boxed as Object; different Task types are not assignable. Direct this self calls and runtime-identical local aliases execute synchronously. Direct external Task/Object async calls in Task try/catch/finally are rejected; protected alias receivers without a proof of self identity are conservatively rejected (use this). Transitive effects are not checked. Replacing a module that has Tasks was added later, for new Task types only (decision 0125); self-delete control unwinding ([described below](#task-self-delete-unwind)) and direct WASM Tasks ([decision 0090](#wasm-tasks)) were added later; explicit delete this is a compile error and runtime self aliases are rejected before invalidation. This is an initial source subset, not complete Task-language acceptance.

> <a id="task-stable-self-alias"></a>Earlier implementation milestone: Task protected blocks now permit local aliases proven to retain self identity: an initializer must load this or another proven alias, and the binding must have no later assignment in the function. Typed locals, parentheses and alias chains are supported. Unproven or reassigned receivers remain rejected. This conservative lexical proof may reject safe code with later writes or same-name shadowing; runtime identity dispatch and Task lifetime rules are unchanged. Transitive effect checks and self-delete unwind remain deferred.

> <a id="task-cleanup-descriptor"></a>Earlier implementation milestone: Task modules distinguish generated finally cleanup from source catches using a sole TRY_CATCH entry with Operand1=-1. This requires Task metadata and an updated supporting runtime; other negative descriptors and mixed cleanup/catch tables are rejected. Source catch-all remains0, typed catches remain positive constant-index-plus-one. Modules without Tasks retain the existing finally encoding. Ordinary exception dispatch, return and nested finally behavior are preserved. This is preparation for self-delete unwinding; self-delete is still unsupported. No opcode IDs or section layout are changed.

> <a id="task-self-delete-unwind"></a>Task source delete now emits TaskDeleteAndUnwind62. Self deletion invalidates the handle immediately, bypasses user catches and visits tagged finally handlers through synchronous self entries. The Task body never resumes. Ordinary nested error handling inside cleanup is allowed; an escaping cleanup error overrides earlier failures and still visits outer cleanup before the Tick fails. An already uncaught error in a finally remains a failure when that finally deletes the Task; a handled user catch does not become a failure. Copied Object locals remain usable, and the active slot is withheld until all entries finish. Constructor self deletion returns a deleted Task handle after cleanup; a cleanup error instead fails new. Legacy TaskDelete58 retains its self-delete rejection before invalidation; recompile to opt into62 and cleanup descriptors. Replacing a module that has Tasks can only add Task types (decision 0125); direct WASM support was added later ([decision 0090](#wasm-tasks)).

> <a id="struct-value-return-flow"></a>Interface exception-flow analysis recognizes returns of already parsed immutable struct values and declared nested struct fields as nonthrowing loads. Whole-expression parentheses, existing aliases and supported conditional/loop/nested-try composition retain this precision. Nominal return validation remains in ordinary parsing. This does not add struct reference fields or struct-to-object conversion. Struct literals that omit a field, calls, properties, indexing, unparsed shadow receivers and general member/reference CFG remain conservative; complete struct literals are proven by decision 0079. This is a bounded L29 refinement, not general CFG completion; runtime and bytecode semantics are unchanged.

> <a id="task-transitive-notification-effects"></a>The rule of decision 0052 (rejecting calls in a Task try/catch/finally that can transitively reach an async call or a notification of another Task) was removed by decision 0088. A call to a Task method from outside that Task runs at the call site, also from inside a Task try/catch/finally.

> <a id="struct-binding-exception-flow"></a>Interface exception-flow analysis recognizes inferred var copies, named let bindings and same-kind local assignments of existing immutable struct values in try regions. Nested declared struct values can be copied too. Ordinary parsing still checks nominal identity; lexical shadows and scope boundaries are preserved. Speculative struct kinds carry no nominal receiver shape, so fields through an unparsed alias, calls, allocation, properties, indexing and member writes remain conservative. Struct const is still unsupported. This bounded L29 refinement changes neither runtime nor bytecode semantics.

> <a id="struct-alias-field-flow"></a>Within try-region analysis, a proven copy of an existing struct carries its nominal type into declared field reads. The proof follows lexical scope and discards shadowed facts. Getters, calls and receivers of unknown nominal type remain conservative.
