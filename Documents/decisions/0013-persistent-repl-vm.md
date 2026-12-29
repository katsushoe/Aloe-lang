# Persistent VM state for the interactive REPL

Status: Accepted, 2026-10-14.

## Context

The compiler produces complete modules with a synthesized `main`. The earlier REPL recompiled and reran the successful statement history for every input, hiding repeated output with a baseline. That repeats input, sleep, queued calls and other effects, and rebuilds every prior object rather than retaining one VM.

## Decision

Compile the full candidate module for each submission so names and types remain compiler-checked, but execute only the new instruction suffix of synthesized `main`. Preserve the VM instance, heap, main-frame locals and pending async CallBuffers between successful submissions. Rebind the verified module only while the VM is quiescent. Completed scheduler contexts are discarded at the next entry; an unfinished pipe context blocks a new submission.

Standalone complete programs containing `main` continue to run in a separate VM and do not change the interactive session. Compile errors do not affect the session. A runtime error faults the interactive session and requires `:reset`. The session does not replay earlier input or other host effects to simulate rollback. This keeps the existing VM heap and host effects from being silently duplicated; the current implementation does not promise transactional rollback of a failing submission.

No opcode, AloeBC encoding or heap representation changes. Reset discards the session VM and locals. Source history remains available for `:history`, `:source` and diagnostics, but it is not executed on successful submissions.

## Alternatives

- Replay all prior source in a fresh VM: rejected because every submission repeats host effects and allocation.
- Add language-level global variables or a session-global opcode: deferred because the current source subset can resume its synthesized `main` using retained frame locals.
- Retry successful history after runtime failure: rejected because `readLine`, `sleep` and future Host APIs cannot be safely repeated.

## Verification and limits

`AloeReplSessionTests` verifies local and class-instance state, same-VM reuse, async calls across submissions followed by `tick()`, standalone-program isolation, and runtime-error fault/reset behavior. Browser and native hosts share `AloeRepl.Core`. Persistent unfinished pipe/scheduler contexts are not yet supported by interactive resumption.

## Function values (2026-12-26)

Lambdas (decision 0094) and struct comparison functions are compiled after `main`, so the body of synthesized `main` ends where the next function starts, not at the end of the code. A function value on the heap holds a function index, and recompiling with another declaration can move the functions. The REPL therefore names every function (a lambda by its position inside its own submission) and `AloeVm.ReplaceModule` moves the function values to the new indexes. A lambda written in a submitted expression, which is not kept in the program, cannot be called by a later submission. Tests: `Test_CompilerLib/AloeReplSessionTests.cs`.

## Static state (2026-12-28)

A program initializes the static state of its classes (decision 0069) at the start of `main`. In the REPL this broke the rule that `main` only grows at its end: a class with a static field, declared after another input, moved the instructions that had already run. The session then failed with "Stack empty." or silently ran earlier statements again. The REPL now tells the compiler (`AloeCompiler.StaticInitializationPlaces`, internal) to initialize the classes of each declaration before the statements submitted after it. The initializers run once, when the declaration is submitted, and cannot read the locals of the session. Programs compiled in any other way are unchanged.

- Reject such a class and ask for `:reset`: rejected because the feature would stay missing.
- Run the whole history again: rejected for the same reason as in Alternatives above.

## Declarations and continued statements (2026-12-28, decision 0125)

Every top-level declaration except `const` can be an input. An input that starts with `else`, `catch` or `finally` is rejected before it is compiled: the compiler would join it to the previous input, whose instructions have already run. A `task` declaration needs `AloeVm.ReplaceModule` to accept Task types, which it now does when the new module keeps every Task type of the old one unchanged.

## Constants, expressions and input ends (2026-12-29, decision 0126)

A `const` input becomes a top-level constant when the program compiles that way, and stays a local of `main` otherwise. An input is an expression or a statement by its last token, not by the braces in its text; only for an input that ends with `}` does the REPL compile it as an expression first. `AloeReplInput.IsComplete` skips character literals and block comments. Two limits stay: an unfinished pipe context cannot wait for the next input, and every input is compiled without the later ones.
