using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

// Decision 0094 part 1: function types, function values (function names and lambdas), value captures and calls.
public sealed class FunctionValueTests
{
    private static List<string> Run(string body, string declarations = "")
    {
        var source = declarations + "\nfunction main(args: string[]): int {\n" + body + "\n    return 0;\n}\n";
        var output = new List<string>();
        var vm = new AloeVm(new AloeCompiler().Compile(source)) { OutputWriter = output.Add };
        vm.RunFromEntryPoint();
        Assert.That(vm.Pop().AsInt, Is.Zero);
        return output;
    }

    private static void CompileError(string body, string message, string declarations = "")
    {
        var source = declarations + "\nfunction main(args: string[]): int {\n" + body + "\n    return 0;\n}\n";
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!;
        Assert.That(error.Message, Does.Contain(message));
    }

    [Test]
    public void FunctionNameBecomesAValue()
        => Assert.That(Run("""
    let f: (int) -> int = twice;
    print(f(21));
    let g: (int, int) -> int = add;
    print(g(f(1), 3));
""", """
function twice(x: int): int { return x * 2; }
function add(a: int, b: int): int { return a + b; }
"""), Is.EqualTo(new[] { "42", "5" }));

    [Test]
    public void ExpressionAndBlockLambdas()
        => Assert.That(Run("""
    let square: (int) -> int = (x: int) => x * x;
    let describe: (string, int) -> string = (name: string, n: int): string => {
        if (n > 1) { return name + "s"; }
        return name;
    };
    let hello: () -> void = () => print("hello");
    let loud: (string) -> void = (s: string) => { print(s + "!"); };
    print(square(7));
    print(describe("cat", 2));
    print(describe("dog", 1));
    hello();
    loud("hey");
"""), Is.EqualTo(new[] { "49", "cats", "dog", "hello", "hey!" }));

    [Test]
    public void CapturesCopyTheValueWhenTheLambdaIsMade()
        => Assert.That(Run("""
    let n: int = 10;
    let label: string = "n=";
    let show: () -> int = (): int => n;
    n = 20;
    print(show());
    let adders: int = 0;
    let addN: (int) -> int = (x: int) => x + n;
    n = 30;
    print(addN(1));
"""), Is.EqualTo(new[] { "10", "21" }));

    [Test]
    public void FunctionValuesPassAndReturn()
        => Assert.That(Run("""
    let inc: (int) -> int = makeAdder(1);
    let ten: (int) -> int = makeAdder(10);
    print(apply(inc, 5));
    print(apply(ten, 5));
    print(apply((x: int) => x - 1, 5));
    let compose: (int) -> int = twiceOf(inc);
    print(compose(0));
""", """
function makeAdder(k: int): (int) -> int { return (x: int) => x + k; }
function apply(f: (int) -> int, value: int): int { return f(value); }
function twiceOf(f: (int) -> int): (int) -> int { return (x: int) => f(f(x)); }
"""), Is.EqualTo(new[] { "6", "15", "4", "2" }));

    [Test]
    public void NestedLambdasCaptureThroughTheOuterLambda()
        => Assert.That(Run("""
    let base: int = 100;
    let outer: (int) -> (int) -> int = (a: int) => (b: int) => base + a + b;
    let inner: (int) -> int = outer(10);
    print(inner(1));
"""), Is.EqualTo(new[] { "111" }));

    [Test]
    public void FunctionValueFieldsInClasses()
        => Assert.That(Run("""
    let c: Counter = new Counter();
    lock (c) { c.step = (x: int) => x + 5; }
    c.tick();
    c.tick();
    lock (c) { print(c.value); print(c.step(1)); c.report(); }
""", """
class Counter {
    field value: int = 0;
    field step: (int) -> int = (x: int) => x + 1;
    field onTick: (int) -> void = (v: int) => print(v);
    public method tick(): void { this.value = this.step(this.value); this.onTick(this.value); }
    public method report(): void { let f: (int) -> int = this.step; print(f(100)); }
}
"""), Is.EqualTo(new[] { "5", "10", "10", "6", "105" }));

    [Test]
    public void LambdaInAMethodUsesANamedThis()
        => Assert.That(Run("""
    let p: Player = new Player();
    let hit: () -> void = p.hitter();
    hit();
    hit();
    lock (p) { print(p.hp); }
""", """
class Player {
    field hp: int = 10;
    public method hitter(): () -> void {
        let self: Player = this;
        return () => { lock (self) { self.hp = self.hp - 3; } };
    }
}
"""), Is.EqualTo(new[] { "4" }));

    [Test]
    public void RecursionThroughAFunctionName()
        => Assert.That(Run("""
    let f: (int) -> int = fact;
    print(f(5));
""", """
function fact(n: int): int { if (n <= 1) { return 1; } return n * fact(n - 1); }
"""), Is.EqualTo(new[] { "120" }));

    [Test]
    public void CallingNullFunctionValueFails()
    {
        var source = """
function one(): int { return 1; }
function main(args: string[]): int {
    let f: () -> int = one;
    delete f;
    print(f());
    return 0;
}
""";
        var vm = new AloeVm(new AloeCompiler().Compile(source)) { OutputWriter = _ => { } };
        var error = Assert.Throws<Aloe.CommonLib.Exceptions.VmException>(() => vm.RunFromEntryPoint())!;
        Assert.That(error.Message, Does.Contain("null function value"));
    }

    [TestCase("let f: (int) -> int = (x: int) => x; f = (y: int): string => \"a\";", "Type mismatch", TestName = "FunctionValue_ResultTypeMustMatch")]
    [TestCase("let f: (int) -> int = (x: string) => 1;", "Type mismatch", TestName = "FunctionValue_ParameterTypesMustMatch")]
    [TestCase("let n: int = 1; let f: () -> int = () => { n = 2; return n; };", "Cannot write to const local 'n'", TestName = "FunctionValue_CapturesAreReadOnly")]
    [TestCase("let f = (x: int) => x;", "Expected Colon", TestName = "FunctionValue_LetNeedsAType")]
    [TestCase("let f: (int) -> int = (x: int) => x; print(f(1, 2));", "received too many arguments", TestName = "FunctionValue_TooManyArguments")]
    [TestCase("let f: (int) -> int = (x: int) => x; print(f());", "expects 1 arguments", TestName = "FunctionValue_TooFewArguments")]
    [TestCase("let f: () -> void = () => print(1); print(f());", "cannot be used as a value", TestName = "FunctionValue_VoidCallIsNotAValue")]
    [TestCase("print(((x: int) => x)(1));", "needs its result type", TestName = "FunctionValue_UntypedLambdaNeedsAResultType")]
    [TestCase("let f: () -> int = () => 1; let g: () -> int = () => 2; print(f == g);", "Function values cannot be compared", TestName = "FunctionValue_EqualityIsACompileError")]
    public void RejectedFunctionValueCode(string body, string message) => CompileError(body, message);

    [Test]
    public void LambdaCannotUseThis()
        => Assert.That(() => new AloeCompiler().Compile("""
class P { field hp: int = 1; method f(): () -> int { return () => this.hp; } }
function main(args: string[]): int { return 0; }
"""), Throws.TypeOf<AloeCompileException>().With.Message.Contains("cannot use 'this'"));

    [TestCase("struct S { field f: () -> int; }", "references are forbidden", TestName = "FunctionValue_NotAStructField")]
    [TestCase("class C { field fs: ((int) -> int)[] = []; }", "Expected '->'", TestName = "FunctionValue_NotAnArrayElement")]
    public void RejectedFunctionTypePlaces(string declarations, string message)
        => Assert.That(() => new AloeCompiler().Compile(declarations + "\nfunction main(args: string[]): int { return 0; }\n"),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));

    [Test]
    public void DirectWasmRejectsFunctionValuesForNow()
        => Assert.That(() => new AloeCompiler().CompileForWasm(
            "function main(args: string[]): int { let f: () -> int = () => 1; return f(); }"),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains("decision 0094 part 3"));

    [Test]
    public void CapturedReferencesSurviveGarbageCollection()
        => Assert.That(Run("""
    let p: Point = new Point();
    let get: () -> int = makeGetter();
    GC.require(); tick(); GC.finish();
    print(get());
""", """
class Point { field x: int = 7; public property X: int { get { return this.x; } } }
function makeGetter(): () -> int {
    let q: Point = new Point();
    return () => q.X;
}
"""), Is.EqualTo(new[] { "7" }));

    // ---- part 2: guarded function types (spec 19.18) ----

    private const string GuardedPlayer = """
class Player {
    guarded field hp: int = 10;
    guarded field onHit: (int) -> guarded void = guarded (damage: int) => { this.hp = this.hp - damage; };
    field log: (string) -> guarded void = (s: string) => print(s);
    guarded method hit(n: int): void { this.onHit(n); }
    public method strike(n: int): void { lock (this) { this.hit(n); } }
    public method report(): void { lock (this) { print(this.hp); } }
}
""";

    [Test]
    public void GuardedFunctionValueRunsWithItsOwnerAsThis()
        => Assert.That(Run("""
    let a: Player = new Player();
    let b: Player = new Player();
    lock (a) { a.onHit(3); a.log("hit a"); }
    b.strike(4);
    a.report();
    b.report();
""", GuardedPlayer), Is.EqualTo(new[] { "hit a", "7", "6" }));

    [Test]
    public void GuardedLambdaReplacedThroughTheOwner()
        => Assert.That(Run("""
    let p: Player = new Player();
    let bonus: int = 5;
    lock (p) {
        p.onHit = guarded (damage: int) => { this.hp = this.hp + bonus - damage; };
        p.onHit(1);
    }
    p.report();
""", GuardedPlayer), Is.EqualTo(new[] { "14" }));

    [Test]
    public void GuardedFunctionValuesCanMoveBetweenOwnersOfTheSameClass()
        => Assert.That(Run("""
    let a: Player = new Player();
    let b: Player = new Player();
    lock (a) {
        a.onHit = guarded (damage: int) => { this.hp = this.hp * damage; };
        let f: (int) -> guarded void = a.onHit;
        lock (b) { b.onHit = f; b.onHit(2); }
    }
    b.report();
    a.report();
""", GuardedPlayer), Is.EqualTo(new[] { "20", "10" }));

    [TestCase("let p: Player = new Player(); p.onHit(1);", "requires own (p) or lock (p)", TestName = "Guarded_CallOutsideTheLock")]
    [TestCase("let p: Player = new Player(); lock (p) { let f: (int) -> guarded void = p.onHit; f(1); }", "needs its owner", TestName = "Guarded_CallWithoutAnOwner")]
    [TestCase("let p: Player = new Player(); own (p) { p.onHit(1); }", "only inside lock", TestName = "Guarded_OwnIsNotALock")]
    [TestCase("let f: (int) -> guarded void = guarded (d: int) => { };", "only be assigned to a guarded function field", TestName = "Guarded_LambdaNeedsAField")]
    [TestCase("let p: Player = new Player(); lock (p) { let f: (int) -> void = p.onHit; }", "Type mismatch", TestName = "Guarded_NotAssignableToPlainType")]
    public void RejectedGuardedFunctionCode(string body, string message) => CompileError(body, message, GuardedPlayer);

    [TestCase("""
class Q { guarded field n: int = 0; field f: () -> guarded void = () => print(1); public method go(): void { this.f(); } }
""", "only inside lock", TestName = "Guarded_ThisCallInAPlainMethod")]
    [TestCase("""
class Q { guarded field n: int = 0; field f: () -> guarded void = () => print(1);
    public method set(o: Q): void { lock (this) { this.f = guarded () => { o.n = 1; }; } } }
""", "requires own (o) or lock (o)", TestName = "Guarded_WritingAnotherObjectsGuardedField")]
    public void RejectedGuardedDeclarations(string declarations, string message)
        => Assert.That(() => new AloeCompiler().Compile(declarations + "\nfunction main(args: string[]): int { return 0; }\n"),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));
}
