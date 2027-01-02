# Changelog

Changes that users of Aloe see in each release. Design decisions are recorded in `Documents/decisions/`.

## Unreleased

- REPL: the text of a tutorial lesson stands between two lines of `=` and has its own color, in the console and in the browser (decision 0134).

## 0.2.1

- REPL: **added** a tutorial of 13 lessons (`:tutorial`, `:next`, `:back`, `:try`) and help for each language feature (`:help <topic>`), in English and Japanese (`:lang en`, `:lang ja`). The browser version has buttons for them. The same text is in `Documents/en` and `Documents/ja` as `Aloe-tutorial.md` and `Aloe-help.md` (decision 0134).
- Browser REPL: the output area has a fixed height and scrolls by itself, and it shows the start of the new output after each action. Before, it grew with each output and moved the buttons out of the window.

## 0.2.0

- **Changed:** a trait method cannot assign a property of the class that applies it (decision 0132). Before, `this.Name = value;` compiled although reading `this.Name` was an error. The same holds for `.Name` in `with (this)`, and `.name()` there calls only methods that the trait declares, includes or requires, like `this.name()`. Declare a method with `require method` and call it instead.
- A string or character literal that is not closed on its line, such as a string with a line break inside, is reported where the literal starts (decision 0132). Before, the error could be about a `{` that is not closed.
- **Added:** `this.Name` reads a property of the own class or a base class (decision 0131). Before, only `this.Name = value;` compiled, and reading it was the error "Unknown field".
- **Added:** a statement can call or assign the last member of a chain, such as `this.list.Add(x);`, `this.point.x = 1;`, `this.items[0].Name = v;` and `make().run();`, and values can continue after any member, such as `this.point.x` and `this.item.next().Name` (decision 0130). Before, most of these were compile errors and needed a local variable.
- **Added:** classes, interfaces, traits and exceptions can be used before their declaration and from any file (decision 0129). An imported class can now be a base class and the type of a field, a parameter or a result, and two classes can refer to each other. An inheritance cycle is a compile error.
- **Changed:** in a class, `h()` now acts like `this.h()` (decision 0128). For a `virtual` method it runs the `override` of the runtime class; before, it ran the method of the base class. A `guarded` method called as `h()` outside `lock (this)` is a compile error; before, it compiled.
- **Changed:** inside a class, struct, trait or Task, `name(...)` calls the method of that type before a function of the same name (decision 0127). Before, the function was called. Static methods of the same class can now be called by their bare name. In static code, field initializers and lambdas, a name that means an instance method is a compile error.
- REPL: a `const` input is declared at the top level when its value is known at compile time, so functions, classes and other constants can use it (decision 0126). Before, it was visible only to later statements.
- REPL: an expression may contain braces, such as `"{x}"` or `P { x: 1 } == p`, and a statement or an expression may end with a comment. Entering `'{'` or `'"'` no longer waits for more input (decision 0126).
- Direct WASM: `object` holds function values and pipes, `cause: e` in an `Error` compiles for an exception value in an `on error` block, and `as` and `is` between array or collection types that never match give the VM's result instead of a compile error (decision 0126).
- The VM no longer slows down with the square of the number of objects when a program creates many objects, when `tick()` frees many, or when `tick()` runs while many are alive. Reading a property no longer takes longer when more objects are alive. Behavior does not change.
- Direct WASM follows the VM in six more cases (decision 0125): a function whose end cannot be reached, such as `if`/`else` that both return, no longer makes a module that engines reject; using a deleted array throws `InvalidReferenceException`; `delete` works on array elements in fields and `unbox` on fields and array elements; an exception is kept when a Task deletes itself in `finally`; `exit()` in a Task, a filter or the error handler fails instead of ending the program.
- REPL: every top-level declaration except `const` can be an input, also after a comment (decision 0125). Before, only `function`, `class` and `import` worked.
- REPL: an input that starts with `else`, `catch` or `finally` is rejected with a message (decision 0125). Before, it ran without looking at the condition and broke the session.
- A property getter may write array elements, Lists, Sets and Maps and call functions that do, like a method (decision 0124). The compiler or the VM rejected this before; direct WASM accepted the indirect cases.
- A shift count outside 0 to 31 throws `ArgumentException` (decision 0124). It was `VmException` before: a `catch (VmException)` for it must be changed.
- The specification now defines integer division and remainder, assignment to variables, escape sequences, comparison of strings and characters, members with the same name, and `this` in constructors as they already work (decision 0124).
- REPL: a class with a static field can be declared after other inputs. Before, this failed with "Stack empty." or ran earlier statements again without an error.
- Direct WASM compiles `new S()` for a struct without a constructor whose fields all have initializers. Only the VM ran it before.
- `new T[n]` makes an array of a given length with default values, and `Array.fill(array, value);` sets every element (decision 0123). Elements of reference types start as invalid references.
- `super(arguments);` as the first statement of a constructor calls the constructor of the base class, so a base class constructor can have parameters (decision 0122). A derived class that does not pass the needed arguments is now an error at its declaration, not at `new`.
- `const Name: Type = value;` can stand at the top level of a file. The value is computed at compile time from literals, other constants and operators, and `import` and `internal` work as for functions (decision 0121).
- `Integer.Parse`, `Byte.Parse`, `Float.Parse` and `Decimal.Parse` turn a string into a number. They throw `FormatException` or `OverflowException` (decision 0120).
- An array or list index out of range throws `IndexOutOfRangeException`, and reading a missing map key throws `KeyNotFoundException` (decision 0120). Both were `VmException` before: a `catch (VmException)` for them must be changed.
- `catch (e)` catches every exception and names it, like `catch (e: Exception)`. A name that starts with an uppercase letter or names a type is still a type (decision 0119).
- `{ ... }` can stand alone as a statement and has its own scope (decision 0119).
- `with (ClassName)` reads and writes static properties: `.Count = .Count + 1;` (decision 0119).
- `using` is a reserved word and cannot be a name any more (decision 0118). It has no syntax yet.
- Unary `-` and `+` accept every numeric expression: `-x`, `-(a + b)`, `3 * -f(1)`, `ifnot -1` (decision 0117). Only literals such as `-5` had a sign before.
- Integer literals outside the `int` range (-2147483648 to 2147483647) are compile errors. They were accepted before and failed later or kept a value `int` cannot have.
- A class constructor must assign every field of a value, pipe or function type that has no initializer (decision 0115). A missing assignment was accepted before and failed when the field was read. Unassigned reference fields stay invalid references.
- `aloec`, `aloevm` and `aloe2wasm` no longer stop when another process is using the log file. They wait up to about one second, then go on without the log file and say so.
- Operators with a non-numeric operand report the operand types instead of an unrelated decimal/float message.
- Language specification: the English version has the sections that only the Japanese version had (2.3.1, 2.4.0, 2.4.1, 4.2.1, 4.3, 5.2.3, 16.2, 18.1.1), type-based `with` is section 4.2.2 in both, and the notes no longer describe the removed Volatile / Committed State or the write ban in getters.

## 0.1.0

First public release. Aloe is experimental: syntax, bytecode and tools may change without compatibility before 1.0.

- Windows x64 MSI for all users, with the .NET runtime included.
- `aloec`: compile and run Aloe source, format it (`aloec format`), a language server for editors (`aloec lsp`), and packages from folders or `https://` addresses.
- `aloevm`: run compiled `.aloebc` files.
- `aloe2wasm`: compile Aloe directly to WebAssembly.
- `aloe-repl`: interactive console.
