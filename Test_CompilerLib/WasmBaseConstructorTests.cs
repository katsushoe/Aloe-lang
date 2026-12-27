namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0122: super(arguments) in class constructors, in the VM and direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string BaseTypes = """
function tag(s: string): string { print(s); return s; }
function arg(n: int): int { print("arg"); return n; }
class Base {
    field n: int;
    field t: string = tag("Base init");
    construct(n: int, s: string) { this.n = n; print("Base " + s); }
    public property N: int { get { return this.n; } }
}

""";

    private const string DerivedTypes = BaseTypes + """
class Middle extends Base {
    field m: int = arg(7);
    construct(k: int) { super(arg(k + 1), "x"); print("Middle"); this.m = this.m + k; }
    public property M: int { get { return this.m; } }
}
class Leaf extends Middle { field q: string = tag("Leaf init"); construct() { super(5); print("Leaf"); } }
class Tail extends Leaf { field z: string = tag("Tail init"); }
class Empty { field x: int = 3; public property X: int { get { return this.x; } } }
class FromEmpty extends Empty { construct() { super(); print("FromEmpty"); } }
class Plain { construct() { print("Plain"); } }
class FromPlain extends Plain { construct() { super(); print("FromPlain"); } }
class Scale { field small: byte; field f: (int) -> int;
    construct(small: byte, f: (int) -> int) { this.small = small; this.f = f; }
    public method apply(x: int): int { let g: (int) -> int = this.f; return g(x); } }
class Times extends Scale { construct(k: int) { super(7, (x: int) => x * k); } }
class Divide extends Base { construct(n: int) { super(10 / n, "d"); } }
trait Greets { public method hi(): int { return 9; } }

""";

    [TestCase("var c = new Middle(1); print(c.N); print(c.M);", "arg|Base init|Base x|arg|Middle|2|8", TestName = "Super_Order")]
    [TestCase("var t = new Tail(); print(t.N); print(t.M);", "arg|Base init|Base x|arg|Middle|Leaf init|Leaf|Tail init|6|12", TestName = "Super_Chain")]
    [TestCase("var e = new FromEmpty(); print(e.X); var p = new FromPlain();", "FromEmpty|3|Plain|FromPlain", TestName = "Super_NoArguments")]
    [TestCase("var t = new Times(3); print(t.apply(4));", "12", TestName = "Super_ByteAndLambda")]
    [TestCase("try { var d = new Divide(0); } catch (e) { print(e.TypeName); } print(new Divide(5).N);", "ZeroDivisionException|Base init|Base d|2", TestName = "Super_ArgumentThrows")]
    public void BaseConstructorsMatchVm(string body, string expected)
        => AssertVmAndWasm(DerivedTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    [Test]
    public void BaseConstructor_RunsForObjectsWithTraits()
    {
        var output = new List<string>();
        var vm = QuietVm(new AloeCompiler().Compile(DerivedTypes +
            "function main(args: string[]): int { var c = new Middle(1) with Greets; print(c.hi()); print(c.N); var b = new Base(3, \"b\") with Greets; print(b.N); return 0; }"));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(string.Join("|", output), Is.EqualTo("arg|Base init|Base x|arg|Middle|9|2|Base init|Base b|3"));
    }

    [TestCase("construct() { }", "must start with 'super(arguments);'")]
    [TestCase("", "must start with 'super(arguments);'")]
    [TestCase("construct() { print(1); super(1, \"a\"); }", "must start with 'super(arguments);'")]
    [TestCase("construct() { { super(1, \"a\"); } }", "must start with 'super(arguments);'")]
    [TestCase("construct() { super(1, \"a\"); super(1, \"a\"); }", "only as the first statement")]
    [TestCase("construct() { super(1, \"a\"); print(super(1)); }", "only as the first statement")]
    [TestCase("construct() { super(1, \"a\"); super.N; }", "only as the first statement")]
    [TestCase("construct() { super(1, \"a\"); } public method again(): void { super(1, \"a\"); }", "only as the first statement")]
    [TestCase("construct() { super(1); }", "expects 2 arguments, found 1")]
    [TestCase("construct() { super(1, \"a\", 2); }", "too many arguments")]
    [TestCase("construct() { super(1, \"a\",); }", "argument after the comma")]
    [TestCase("construct() { super(\"a\", \"a\"); }", "Type mismatch")]
    [TestCase("construct() { super(1, \"a\") }", "Expected Semicolon")]
    [TestCase("field q: int = 1; construct() { super(this.q, \"a\"); }", "cannot use this")]
    [TestCase("private method q(): int { return 1; } construct() { super(q(), \"a\"); }", "cannot use this")]
    [TestCase("field q: int; construct() { super(1, \"a\"); }", "must assign field 'q'")]
    public void BaseConstructors_Reject(string members, string message)
    {
        var source = BaseTypes + "class Derived extends Base { " + members + " } function main(args: string[]): int { return 0; }";
        Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!.Message, Does.Contain(message));
    }

    [TestCase("class C { construct() { super(); } }", "has no base class")]
    [TestCase("struct S { field a: int; construct() { super(); this.a = 1; } }", "only as the first statement")]
    [TestCase("function f(): void { super(); }", "only as the first statement")]
    public void Super_RejectedOutsideDerivedClasses(string declaration, string message)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            declaration + " function main(args: string[]): int { return 0; }"))!.Message, Does.Contain(message));
}
