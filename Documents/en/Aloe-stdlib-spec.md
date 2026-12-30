# Aloe Standard Library Specification (Draft, English Version)

edit-version: 10\
edit-date: 2026-12-30T05:00:36+09:00

Draft • English • Core System / Log / Globals

## Chapters

- [0. Overview](#ch0)
- [1. Namespaces and import rules](#ch1)
- [2. Naming rules (functions / constants)](#ch2)
- [3. Global constants (aloe)](#ch3)
- [4. aloe.system (system functions)](#ch4)
- [5. aloe.log (log levels / log functions)](#ch5)
- [6. Error handlers and handling of LogLevel](#ch6)
- [7. Aloe Runtime Object / Tick Integration](#ch7)

> This document is a draft of the **core part of the standard library (StdLib)** that is built on top of the Aloe language specification.\
> At this moment, the focus is on the following three components:

- **Global constants** that belong to the `aloe` namespace
- **System functions** (print / exit / error handlers, etc.) that belong to the `aloe.system` namespace
- **Log level constants and logging functions** that belong to the `aloe.log` namespace

> In the future, additional chapters will be added for libraries such as file I/O and collection operations, but those are out of scope for this document.

---

<a id="ch0"></a>

## 0. Overview

The Aloe standard library provides common functionality for building practical applications on top of the syntax, type system, and exception model defined in the language specification.\
This specification defines the following elements which are strongly tied to the Aloe runtime environment:

- **Global constants** that provide access to compile-time and runtime environment information
- **System functions** that handle standard output, standard error, process termination, etc.
- **Log level constants and logging APIs**, together with the associated **global error handler**

---

<a id="ch1"></a>

## 1. Namespaces and import rules

### 1.1 Core namespaces

- `aloe`
  - Defines **global constants** related to Aloe as a whole, such as version and target information.
  - This is a specially treated namespace: all of its constants can be referenced **without import**.
- `aloe.system`
  - Defines **system functions** such as standard output, standard error, process exit, error handlers, and so on.
  - This namespace can also be used **without import**.
- `aloe.log`
  - Provides a `bitfield enum LogLevel` representing log levels, and a set of logging functions.
  - Unlike `aloe` and `aloe.system`, this namespace **requires an explicit import**.

### 1.2 import example

```
import aloe.log.LogLevel;
import aloe.log.log;
import aloe.log.log_ex;


function main(args: string[]): int {
    log(LogLevel.Info, "Application started");
    return 0;
}
```

---

<a id="ch2"></a>

## 2. Naming rules (functions / constants)

### 2.1 System functions / library functions

Names of **functions** provided by the standard library follow these rules:

- Form: **lower snake case (`lower_snake_case`)**
- Examples:
  - `print`
  - `println`
  - `echo`
  - `exit`
  - `set_error_handler`
  - `clear_error_handler`
  - `log`
  - `log_ex`

### 2.2 Global constants / magic constants

All **global constants** and **magic constants** provided by the Aloe standard library follow the rules below:

- Form: **upper snake case (`UPPER_SNAKE_CASE`)**
- Examples:
  - `ALOE_VERSION`, `ALOE_MAJOR_VERSION`
  - `ALOE_TARGET`, `ALOE_OS`, `ALOE_DEBUG`
  - `ALOE_INT_MIN`, `ALOE_INT_MAX`
  - `ALOE_BINDIR`, `ALOE_PLUGINDIR`
  - `__FILE__`, `__LINE__`, `__FUNCTION__`

---

<a id="ch3"></a>

## 3. Global constants (`aloe` namespace)

Decision 0060 (implemented): compile-time constants are inlined (compiler version, `ALOE_DEBUG` from the compilation setting, int32 and binary32 ranges, `ALOE_EOL` = " ", and the location constants). `ALOE_OS`, `ALOE_TARGET`, `ALOE_BINDIR`, `ALOE_PLUGINDIR`, `ALOE_DIR_SEPARATOR` and `ALOE_MAX_PATHLEN` are read from the executing VM at run time (browser: target "wasm", path constants empty, MAX_PATHLEN 0). `__FILE__` is the logical path relative to the source root with "/" separators (`<stdin>` or `<repl>` when there is no file); absolute paths are never embedded. `__FUNCTION__`, `__METHOD__` and `__CLASS__` are compile errors outside their declarations; `__TRAIT__` is unavailable until traits exist. Names starting with `ALOE_` and names of the form `__name__` are reserved.

All constants defined here belong to the `aloe` namespace, but are specially treated as **referenceable without import**.

### 3.1 Version / build information

```
namespace aloe {
    const ALOE_VERSION:         string;
    const ALOE_MAJOR_VERSION:   int;
    const ALOE_MINOR_VERSION:   int;
    const ALOE_RELEASE_VERSION: int;


    const ALOE_TARGET: string;
    const ALOE_OS:     string;


    const ALOE_DEBUG: bool;
}
```

- `ALOE_VERSION`
  - The full Aloe version string (example: `"5.2.7-extra"`).
- `ALOE_MAJOR_VERSION`
  - The major version (example: `"5.2.7-extra"` → `5`).
- `ALOE_MINOR_VERSION`
  - The minor version (example: `"5.2.7-extra"` → `2`).
- `ALOE_RELEASE_VERSION`
  - The release (patch) number (example: `"5.2.7-extra"` → `7`).
- `ALOE_TARGET`
  - The build target (examples: `"x86"`, `"x64"`, `"arm"`, `"wasm"`).
- `ALOE_OS`
  - The OS family at build time.
  - Its value is one of:
    - `"Windows"`, `"BSD"`, `"Darwin"`, `"Solaris"`, `"Linux"`, `"Unknown"`
- `ALOE_DEBUG`
  - `true` in debug builds only, and `false` otherwise (e.g. release builds).
  - The value is fixed at compile time and does not change at runtime.

### 3.2 Numeric ranges

```
namespace aloe {
    const ALOE_INT_MIN:   int;
    const ALOE_INT_MAX:   int;
    const ALOE_FLOAT_MIN: float;
    const ALOE_FLOAT_MAX: float;
}
```

- `ALOE_INT_MIN` / `ALOE_INT_MAX`
  - The minimum / maximum values representable by the `int` type in Aloe.
  - The bit width is VM-implementation-dependent, but these constants always represent the “safe range” for that implementation.
- `ALOE_FLOAT_MIN`
  - The **smallest positive normalized** value for the `float` type (the smallest finite value greater than 0).
- `ALOE_FLOAT_MAX`
  - The **maximum finite value** for the `float` type (excluding Infinity).

### 3.3 Paths, directories, end-of-line

```
namespace aloe {
    const ALOE_BINDIR:        string;
    const ALOE_PLUGINDIR:     string;
    const ALOE_MAX_PATHLEN:   int;
    const ALOE_DIR_SEPARATOR: string;
    const ALOE_EOL:           string;
}
```

- `ALOE_BINDIR`
  - The directory path where the Aloe binary (executable / host runtime) resides.
  - It is recommended that this be an absolute path in implementations.
- `ALOE_PLUGINDIR`
  - The directory path where extension plugins (filters, annotations, etc.) are installed.
- `ALOE_MAX_PATHLEN`
  - The maximum number of characters for path strings that the Aloe standard library supports.
  - How file APIs behave when passed a path exceeding this length is defined in the standard library specification.
- `ALOE_DIR_SEPARATOR`
  - A single-character string representing the OS-dependent path separator.
  - On Windows systems this is `"\"`, and on Unix-like systems (Linux / BSD / Darwin, etc.) this is `"/"`.
- `ALOE_EOL`
  - The logical newline string.
  - The default implementation uses `"\n"`.

### 3.4 Magic constants (location / context)

```
namespace aloe {
    const __FILE__:     string;
    const __DIR__:      string;
    const __LINE__:     int;
    const __FUNCTION__: string;
    const __METHOD__:   string;
    const __CLASS__:    string;
    const __TRAIT__:    string;
}
```

- `__FILE__`
  - The logical path of the current source file.
- `__DIR__`
  - The directory part of `__FILE__`.
  - If there is no parent directory, `"."` is used.
- `__LINE__`
  - The current line number (1-based).
- `__FUNCTION__`
  - The simple name of the current function / method.
- `__METHOD__`
  - The fully qualified name of the current method (example: `"Aloe.Sample.App.Run"`).
- `__CLASS__`
  - The fully qualified name of the current class / struct / enum.
  - Defined only inside the corresponding declaration.
- `__TRAIT__`
  - The fully qualified name of the current trait.
  - Defined only inside a trait declaration.

---

<a id="ch4"></a>

## 4. `aloe.system` (system functions)

`aloe.system` provides system functions that are tightly coupled with the runtime environment, such as standard output, process termination, and error handlers.\
Unlike other namespaces, **all of its functions can be accessed without import.**

### 4.1 Standard output

```
namespace aloe.system {
    function print(message: string): void;
    function println(message: string): void;
    function echo(message: string): void;
}
```

- `print(message: string)`
  - Writes `message` to the standard output.
  - No newline is appended at the end of the output.
- `println(message: string)`
  - Writes `message` to the standard output, then outputs `ALOE_EOL`.
- `echo(message: string)`
  - Equivalent to `print`; writes the string without appending a newline.

### 4.2 Process termination

```
namespace aloe.system {
    function exit(): void;
    function exit(code: int): void;
}
```

- `exit()`
  - Terminates the process.
  - The return (exit) code is regarded as `0`.
- `exit(code: int)`
  - Terminates the process and returns the specified `code` as the exit code.

Decision 0076 (implemented):

- Callable only from `main` and free functions it calls synchronously, outside Tick processing. In class methods it is a compile error; from Object or Task code, filters, Tick processing or the error handler it is a VM error.
- `exit` is not an exception: no `catch` catches it and no `finally` runs. The VM stops immediately.
- Waiting pipe/filter contexts are discarded; this is not a deadlock. Standard output and standard error are flushed. `set_error_handler` is not called.
- The code is used as is (int32, no range check). `aloec run` and `aloevm` return the `exit` code, otherwise the return value of `main`; runtime errors return 1.
- In the REPL, the input stops, `exit code N` is shown and the session is reset as with `:reset`; the REPL itself keeps running.
- No import is needed. A user-declared function named `exit` takes precedence; `aloe.system.exit` is then a compile error (hidden by the declaration), as for other `aloe.system` names. Direct WASM calls the host import `aloe.exit` (decision 0086).

### 4.3 Numeric conversion

```
namespace aloe.system {
    function to_int(value): int;         // int, byte, char, float, decimal
    function to_float(value): float;     // int, byte, float, decimal
    function to_byte(value): byte;       // int, byte, char, float, decimal
    function to_char(value): char;       // int, byte, char
    function to_decimal(value): decimal; // int, byte, float, decimal
}
```

Decision 0080 (implemented):

- These are the only numeric conversions. `as` still performs no conversion, and no implicit conversion is added. Other operand types (bool, string, enum, struct, object and so on) are compile errors; parsing strings is a separate feature.
- Conversions to int, byte and char truncate toward zero. `char` converts to and from its UTF-16 code unit. Conversions to float round to the nearest binary32 (ties to even). `to_decimal` of a float uses its shortest round-trip decimal text (0.1 becomes 0.1); int and byte convert exactly.
- A result outside the target range (int32, 0..255, 0..65535, the decimal range), or a nonzero value that would round to zero, raises `OverflowException` at run time, also for constant arguments.
- No import is needed; a user-declared function of the same name takes precedence. Direct WASM implements every conversion with the same results, including those with decimal (decision 0091); failures raise the same `OverflowException`, which traps when it is not caught.

---

<a id="ch5"></a>

## 5. `aloe.log` (log levels / log functions)

`aloe.log` provides a bitfield enum for log levels and basic logging functions.\
**This namespace requires an explicit import.**

### 5.1 LogLevel (log level constants)

```
namespace aloe.log {
    bitfield enum LogLevel {
        None  : b(0),


        Fatal : b(1),
        Error : b(2),
        Warn  : b(3),
        Info  : b(4),
        Debug : b(5),
        Trace : b(6),


        All   = Fatal | Error | Warn | Info | Debug | Trace
    }
}
```

- `LogLevel` is a `bitfield enum`, so you can specify combinations using bitwise OR.
- Typical use cases:
  - Configuring “up to which level should be output” on the logger side.
  - Specifying “which levels of errors should be handled” when registering an error handler.

### 5.2 Logging functions

```
namespace aloe.log {
    function log(level: LogLevel, message: string): void;
    function log_ex(level: LogLevel, message: string, ex: Exception): void;
}
```

```
import aloe.log.*;

function main(args: string[]): int {
    log(LogLevel.Warn, "disk low");
    try { save(); } catch (e: Exception) { log_ex(LogLevel.Error, "save failed", e); }
    return 0;
}
// [2026-12-01 10:00:00.000 +09:00] [WARNING] disk low
// [2026-12-01 10:00:00.001 +09:00] [ERROR] save failed (IOException: denied)
```

Decision 0074, implemented 2026-12-01.

- Both functions write one line through the VM logger. Destination (console and/or file), timestamp and filtering follow the `logging` section of `aloevm.json` (`enabled`, `consoleEnabled`, `fileEnabled`, `includeTimestamp`, `minimumLevel`). No new setting is added.
- Level names: `Fatal` → FATAL, `Error` → ERROR, `Warn` → WARNING, `Info` → INFO, `Debug` → DEBUG, `Trace` → TRACE. The VM minimum level gains `Trace` (below Debug) and `Fatal` (above Error); the default `minimumLevel` stays Debug, so Trace is not written by default.
- `log_ex` appends `(TypeName: Message)` of the exception. `ex` is an exception value: a built-in or declared exception type, or `ExceptionInfo`.
- `level` must hold exactly one level. A value with several bits (including `All`) or `None` is a VM error at run time.
- Argument types are checked at compile time; both functions are statements without a value. They need an import or the fully qualified name (decision 0058). A user function with the same name takes precedence over an imported one.
- They may be called anywhere, including Object and Task code during `tick()`. They never call the handler registered with `set_error_handler`.

---

<a id="ch6"></a>

## 6. Error handlers and handling of LogLevel

Decision 0066, implemented 2026-12-01. `set_error_handler` registers a **reporting-only final handler**: it is told about a failure that ends the program, and it cannot stop termination or resume processing.

- Handle on the spot: `try`/`catch`. Class `on error` and `CallBuffer.onError` were removed by decision 0088.
- Receive the final report: `set_error_handler` (this chapter).

### 6.1 Error handler registration API

```
import aloe.log.LogLevel;

function onFatal(level: LogLevel, message: string, ex: ExceptionInfo): void {
    print(ex.TypeName);
    print(message);
}

function main(args: string[]): int {
    set_error_handler(onFatal, LogLevel.Error | LogLevel.Fatal);
    // ...
    clear_error_handler();
    return 0;
}
```

- `set_error_handler(handler[, levels])` and `clear_error_handler()` are in `aloe.system` and need no import. `LogLevel` is in `aloe.log` and needs an import or the fully qualified name `aloe.log.LogLevel` (decision 0058).
- `handler` is the name of a free function with the signature `(level: LogLevel, message: string, ex: ExceptionInfo): void`. Function values in general are not introduced; any other argument is a compile error.
- `levels` is a `LogLevel` value (bitwise OR of levels); when omitted it is `LogLevel.All`. Any other type is a compile error.
- The last registration wins. `clear_error_handler()` removes it and restores the VM's default behavior.
- Only code outside Objects (`main` and free functions) may set or clear the handler. A call in a class method, constructor or Task is a compile error; a call while `tick()` runs Task entries is a VM error.

### 6.2 When the handler is called

- An exception that leaves `main`, including a failed Tick: `level = LogLevel.Fatal`.
- A fatal VM error while the program runs (for example an internal VM error): `level = LogLevel.Fatal`.
- After the handler returns, the default behavior continues unchanged: the error is written to standard error and the VM ends with exit code 1.
- `message` is the text the default behavior reports (for a thrown exception `TypeName: Message`); `ex` carries the exception's `Message` and `TypeName`.
- The handler is not called for: exceptions caught by `try`/`catch` (including a failed Tick caught in `main`), calls to `aloe.log` functions, and a normal end of the program.
- When `levels` does not include the level, the handler is not called and only the default behavior runs.
- Host API errors are ordinary synchronous exceptions (decision 0067); they reach the handler only when they leave `main`.

### 6.3 Errors inside the handler and the REPL

- An exception inside the handler is ignored. The handler is not called again, and termination continues with the original error.
- In the REPL the handler is called and its output is shown with the error of that input. The REPL itself does not exit; as before, the session must be reset after a runtime error (`:reset`).
- Registration uses one syscall added at the end (71). Existing syscall numbers, opcodes and the AloeBC container format are unchanged.

---

<a id="ch7"></a>

## 7. Aloe Runtime Object / Tick Integration

This chapter defines the boundary between the standard library and Aloe Runtime's Object / Tick execution model. The semantics of Object ownership, `lock`, `tick()` and Reference Groups are defined by the language and VM specifications.

> <a id="stdlib-step5b"></a>Decision 0088 step 5b (2026-12-08) removed `async`, the CallBuffer and Tick Quiescence. Methods, including Host APIs, run at the call site; `tick()` calls `run()` of each running Task once. Step 5c (2026-12-08) removed Volatile / Committed State and the Tick Commit. This chapter describes the current behavior.

### 7.1 Object state access

- When a standard-library or Host API exposes class Object state, synchronous external reads use public properties.
- External state-change requests use public methods, which run at the call site.
- Standard APIs do not use public property setters or direct external writes to class member variables.

### 7.2 Positioning of tick()

- `tick()` is a Runtime intrinsic or dedicated statement that synchronously executes a VM Tick from main.
- `tick()` is not fixed as an ordinary `aloe.system` library function.
- When it returns, `run()` of each running Task has been called once, the runtime roots have been refreshed, unreachable Objects have been freed, and the Reference Graph has been updated. It does not run physical GC Plan / Sweep / Move / FreeBlock work.

### 7.3 Host synchronous Queries

Decision 0067 resolves 7.3–7.5: Host APIs are static synchronous methods executed at the call site. Called from a Task's `run()` they run inside the Tick; called from main they run outside it. Their exceptions are ordinary synchronous exceptions catchable at the call site; an uncaught one propagates to the caller: from a Task's `run()` it fails the `tick()`, and from main it leaves main (decision 0088). Host side effects are not rolled back when a Tick fails (like `print`); to avoid them, change Object state inside the Tick and call the Host API from main after `tick()` returns. Thread safety under concurrent calls is a property of each Host API implementation and is documented per API, outside the language specification. The former 7.4 statement that Host commands are public static async methods is withdrawn.

Static methods such as Keyboard.isDown / isPressed may synchronously query Host state and return a value immediately on the calling thread.

- A Host may run several VMs on different threads. Each API documents its safety under concurrent calls (decision 0067).

### 7.4 Host commands

- Operations such as Audio.play, Network.send, or Renderer commands may be provided as static synchronous methods, which run at the call site (decision 0067).

### 7.5 Host side effects and Tick Atomicity

Host side effects such as Audio / Network / File / Renderer operations happen at once at the call site. They are not delayed until the end of a `tick()`, and a failed `tick()` does not undo them (decision 0067).

### 7.6 Outside the Standard Library responsibility

- `lock`, the Task scheduler and `tick()` are AloeVM / Runtime responsibilities.
- Reference Counting, Reference Groups, Destruction Candidates, and Runtime Temporary References are VM lifetime-management mechanisms.
- The standard library does not expose these internal structures as public APIs.

### 7.7 Current VM Host intrinsics

The VM currently exposes `readLine()` and `sleep(ms)` as global Host intrinsics; they are not ordinary functions in `aloe.system` and require no import.

- `readLine(): string` synchronously requests one line from the configured Host input provider (default: `Console.ReadLine`). If the provider returns no line at end-of-input, the intrinsic returns the empty string.
- `sleep(ms: int): void` accepts a non-negative signed int32 duration in milliseconds and calls the configured Host timer handler (default: `Thread.Sleep`) synchronously on the calling VM thread.
- `readLine` requires `AloeHostCapability.ConsoleInput`; `sleep` requires `AloeHostCapability.Timer`. `AloeVmSettings.AllowedHostCapabilities` controls access and defaults to `AloeHostCapability.All`. When a capability is denied, the VM raises `VmException` before invoking the Host handler.
- The browser REPL disables Host capabilities, so both intrinsics are rejected there; see [the browser REPL Host capability decision](../decisions/0019-browser-repl-host-capabilities.md).
- In direct WASM (decision 0097 item 6) both intrinsics call synchronous host imports, `aloe.read_line()` and `aloe.sleep(ms)`; the host decides whether to provide them. See the language specification note on direct WASM runtime features.

---

<a id="editor-notes"></a>

## Appendix: Editing policy (not part of the specification body)

> **Editing policy for generative AI (Aloe Standard Library Specification):**\
> ・This document is maintained under the same editing policy as the Aloe language specification and the AloeVM specification.\
> ・The Japanese and English versions (chapter structure, headings, and the meaning of the text) must always be kept in sync. Do not simplify or extend only one side arbitrarily.\
> ・Within the standard library specification, `edit-version` must be monotonically increasing, and it is incremented by +1 only when the specification body (including samples) is changed. Do not decrease or roll it back.\
> ・`edit-date` must always contain the “current time in Asia/Tokyo at the moment the edit is applied” in ISO 8601 format. Do not use guessed times or times in other time zones.\
> ・As a rule, unrelated parts must not be changed. Even if the meaning is the same, do not “helpfully” change variable names, method names, or wording.\
> ・If you want to add new specification items or modify existing specifications in a way that changes their meaning, you must first consult the user and obtain agreement before applying the changes.\
> ・Always treat the full text that the user most recently provided as the “canonical” text, and apply only the minimal diffs against that version.\
> ・If you can no longer reconstruct the latest text locally, or if you are unsure what the latest version is, stop editing and ask the user for confirmation instead of continuing to apply changes.
