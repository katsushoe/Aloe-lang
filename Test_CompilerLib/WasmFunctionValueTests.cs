using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0094 part 3: function values behave the same in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string FunctionValueTypes = """
function twice(x: int): int { return x * 2; }
function add(a: int, b: int): int { return a + b; }
function fact(n: int): int { if (n <= 1) { return 1; } return n * fact(n - 1); }
function makeAdder(k: int): (int) -> int { return (x: int) => x + k; }
function apply(f: (int) -> int, value: int): int { return f(value); }
function twiceOf(f: (int) -> int): (int) -> int { return (x: int) => f(f(x)); }
struct P { field x: int; field y: int; }
exception AppError { field code: int; }
class Node { field v: int = 7; public property V: int { get { return this.v; } } }
function makeGetter(): () -> int { let q: Node = new Node(); return () => q.V; }
class Counter {
    field value: int = 0;
    field step: (int) -> int = (x: int) => x + 1;
    field onTick: (int) -> void = (v: int) => print(v);
    public method tick(): void { this.value = this.step(this.value); this.onTick(this.value); }
    public method report(): void { let f: (int) -> int = this.step; print(f(100)); }
}
class Hitter {
    field hp: int = 10;
    public method hitter(): () -> void { let self: Hitter = this; return () => { lock (self) { self.hp = self.hp - 3; } }; }
}
class Player {
    guarded field hp: int = 10;
    guarded field onHit: (int) -> guarded void = guarded (damage: int) => { this.hp = this.hp - damage; };
    field log: (string) -> guarded void = (s: string) => print(s);
    guarded method hit(n: int): void { this.onHit(n); }
    public method strike(n: int): void { lock (this) { this.hit(n); } }
    public method report(): void { lock (this) { print(this.hp); } }
}

""";

    [TestCase("let f: (int) -> int = twice; print(f(21)); let g: (int, int) -> int = add; print(g(f(1), 3)); let h: (int) -> int = fact; print(h(5));", TestName = "WasmFunctionValue_Names")]
    [TestCase("let d: (string, int) -> string = (name: string, n: int): string => { if (n > 1) { return name + \"s\"; } return name; }; let hello: () -> void = () => print(\"hello\"); print(d(\"cat\", 2)); print(d(\"dog\", 1)); hello();", TestName = "WasmFunctionValue_Lambdas")]
    [TestCase("let n: int = 10; let show: () -> int = (): int => n; n = 20; print(show()); let addN: (int) -> int = (x: int) => x + n; n = 30; print(addN(1));", TestName = "WasmFunctionValue_CaptureByValue")]
    [TestCase("print(apply(makeAdder(1), 5)); print(apply(makeAdder(10), 5)); print(apply((x: int) => x - 1, 5)); let c: (int) -> int = twiceOf(makeAdder(1)); print(c(0));", TestName = "WasmFunctionValue_PassAndReturn")]
    [TestCase("let base: int = 100; let outer: (int) -> (int) -> int = (a: int) => (b: int) => base + a + b; let inner: (int) -> int = outer(10); print(inner(1));", TestName = "WasmFunctionValue_Nested")]
    [TestCase("let c: Counter = new Counter(); lock (c) { c.step = (x: int) => x + 5; } c.tick(); c.tick(); lock (c) { print(c.value); print(c.step(1)); c.report(); }", TestName = "WasmFunctionValue_Fields")]
    [TestCase("let p: Hitter = new Hitter(); let hit: () -> void = p.hitter(); hit(); hit(); lock (p) { print(p.hp); }", TestName = "WasmFunctionValue_NamedThis")]
    [TestCase("let f: float = 1.5; let b: bool = true; let c: char = 'q'; let s: string = \"t\"; let d: decimal = 1.10:d; let show: () -> void = () => { print(f); print(b); print(c); print(s); print(d); }; show();", TestName = "WasmFunctionValue_CaptureKinds")]
    [TestCase("let half: (float) -> float = (x: float) => x / 2.0; let no: (bool) -> bool = (x: bool) => x == false; let same: (char) -> char = (x: char) => x; let dec: (decimal) -> decimal = (x: decimal) => x + 0.10:d; print(half(5.0)); print(no(true)); print(same('z')); print(dec(1.00:d));", TestName = "WasmFunctionValue_SignatureKinds")]
    [TestCase("let p: P = P { x: 3, y: 4 }; let xs: int[] = [1, 2, 3]; let sum: (P) -> int = (q: P) => q.x + p.y + xs[2]; print(sum(P { x: 10, y: 0 })); let len: (int[]) -> int = (a: int[]) => a.Length; print(len(xs));", TestName = "WasmFunctionValue_StructsAndArrays")]
    [TestCase("let boom: (int) -> int = (x: int): int => { if (x > 1) { throw AppError { Message: \"too big\", code: 7 }; } return x; }; print(boom(1)); try { print(boom(2)); } catch (e: AppError) { print(e.Message); }", TestName = "WasmFunctionValue_Throws")]
    [TestCase("let get: () -> int = makeGetter(); GC.require(); tick(); GC.finish(); print(get());", TestName = "WasmFunctionValue_CapturedReferenceLives")]
    [TestCase("let f: (int) -> int = twice; let i: int = 0; while (i < 3) { let g: (int) -> int = f; let k: int = i; f = (x: int) => g(x) + k; i = i + 1; } print(f(5)); print(f == invalid); delete f; print(f == invalid);", TestName = "WasmFunctionValue_LoopAndNull")]
    [TestCase("let a: Player = new Player(); let b: Player = new Player(); lock (a) { a.onHit(3); a.log(\"hit a\"); } b.strike(4); a.report(); b.report();", TestName = "WasmFunctionValue_GuardedOwner")]
    [TestCase("let p: Player = new Player(); let bonus: int = 5; lock (p) { p.onHit = guarded (damage: int) => { this.hp = this.hp + bonus - damage; }; p.onHit(1); } p.report();", TestName = "WasmFunctionValue_GuardedCapture")]
    [TestCase("let a: Player = new Player(); let b: Player = new Player(); lock (a) { a.onHit = guarded (damage: int) => { this.hp = this.hp * damage; }; let f: (int) -> guarded void = a.onHit; lock (b) { b.onHit = f; b.onHit(2); } } b.report(); a.report();", TestName = "WasmFunctionValue_GuardedMoves")]
    public void FunctionValuesMatchInVmAndDirectWasm(string body)
        => AssertTaskParity(FunctionValueTypes + "function main(args: string[]): int { " + body + " return 0; }");

    [TestCase("let l: int() = (5, 6); let f: () -> int = () => l[0]; print(f());", "capturing the List, Set or Map 'l'", TestName = "WasmFunctionValue_CollectionCaptureRejected")]
    [TestCase("let f: (int()) -> int = (l: int()) => l[0]; print(f((5, 6)));", "parameters or results", TestName = "WasmFunctionValue_CollectionParameterRejected")]
    public void UnsupportedFunctionValuesAreRejected(string body, string message)
        => Assert.That(() => new AloeCompiler().CompileForWasm("function main(args: string[]): int { " + body + " return 0; }"),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));

    [Test]
    public void InvalidFunctionValueCallTrapsInDirectWasm()
    {
        using var actual = RunNode(new AloeCompiler().CompileForWasm(
            "function one(): int { return 1; } function main(args: string[]): int { let f: () -> int = one; delete f; print(f()); return 0; }"), Host);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
    }
}
