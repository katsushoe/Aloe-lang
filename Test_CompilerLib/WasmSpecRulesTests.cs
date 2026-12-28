namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0124: getters write like methods, shift counts, and the rules that were not specified, in the VM and direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string GetterTypes = """
class G {
    field a: int[] = [1, 2];
    field l: int() = (1, 2);
    field s: int{} = {1};
    field m: map<string/int> = ["k": 1];
    static field count: int = 5;
    public property Element: int { get { this.a[0] = this.a[0] + 1; return this.a[0]; } }
    public property Filled: int { get { Array.fill(this.a, 7); return this.a[1]; } }
    public property Called: int { get { change(this.a); return this.a[0]; } }
    public property Added: int { get { var l = this.l; l.Add(3); return this.l.Length; } }
    public property InSet: bool { get { var s = this.s; s.Add(9); return s.Contains(9); } }
    public property Mapped: int { get { var m = this.m; m.Set("k", 8); return this.m["k"]; } }
    public property Local: int { get { return total(); } }
    public static property Shared: int { get { let t: int[] = [count]; t[0] = t[0] + 1; count = t[0]; return t[0]; } }
}
interface HasN { property N: int { get; } }
class Impl implements HasN {
    field a: int[] = [0];
    public property N: int { get { this.a[0] = this.a[0] + 1; return this.a[0]; } }
}
function change(a: int[]): void { a[0] = 40; }
function total(): int { let t: int[] = [0]; var i = 0; while (i < 4) { t[0] = t[0] + i; i = i + 1; } return t[0]; }

""";

    [TestCase("let g: G = new G(); print(g.Element); print(g.Element);", "2|3", TestName = "Getter_WritesElement")]
    [TestCase("let g: G = new G(); print(g.Filled);", "7", TestName = "Getter_FillsArray")]
    [TestCase("let g: G = new G(); print(g.Called); print(g.Element);", "40|41", TestName = "Getter_CallsWriter")]
    [TestCase("let g: G = new G(); print(g.Added); print(g.Added);", "3|4", TestName = "Getter_AddsToList")]
    [TestCase("let g: G = new G(); print(g.InSet); print(g.Mapped);", "true|8", TestName = "Getter_WritesSetAndMap")]
    [TestCase("let g: G = new G(); print(g.Local);", "6", TestName = "Getter_CallsFunctionWithLocalArray")]
    [TestCase("print(G.Shared); print(G.Shared);", "6|7", TestName = "Getter_StaticWritesElement")]
    [TestCase("let h: HasN = new Impl(); print(h.N); print(h.N);", "1|2", TestName = "Getter_ThroughInterface")]
    public void GettersWriteLikeMethods(string body, string expected)
        => AssertVmAndWasm(GetterTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    [TestCase("print(1 << n);", 32)]
    [TestCase("print(1 << n);", -1)]
    [TestCase("print(1 >> n);", 32)]
    [TestCase("print(1 >> n);", -1)]
    public void ShiftCountOutOfRange_ThrowsArgumentException(string statement, int count)
        => AssertVmAndWasm("function main(args: string[]): int { let n: int = " + count + "; try { " + statement +
            " } catch (e: ArgumentException) { print(e.TypeName); print(e.Message); } return 0; }",
            "ArgumentException|Shift count must be from 0 to 31.");

    [TestCase("let a: int = -7; print(a / 2); print(a % 2); print(7 % -2);", "-3|-1|1", TestName = "Rule_DivisionTruncates")]
    [TestCase("let a: int = -2147483648; let b: int = -1; print(a % b); try { print(a / b); } catch (e) { print(e.TypeName); }",
        "0|OverflowException", TestName = "Rule_DivisionOfMinimum")]
    [TestCase("let a: int[] = [1, 2]; foreach (x in a) { x = x + 10; print(x); } print(a[0]);", "11|12|1", TestName = "Rule_ForeachVariableAssigned")]
    [TestCase("print('a' < 'b'); print(\"ab\" == \"ab\"); print(\"ab\" != \"aB\");", "true|true|true", TestName = "Rule_Comparison")]
    [TestCase("print(1 << 31); print(1 >> 0);", "-2147483648|1", TestName = "Rule_ShiftLimits")]
    public void SpecifiedRulesMatchVm(string body, string expected)
        => AssertVmAndWasm("function main(args: string[]): int { " + body + " return 0; }", expected);

    [Test]
    public void ConstructorPassesThisAndCallsOverride()
        => AssertVmAndWasm("""
class A { field n: int; construct() { this.n = 1; show(this); print(this.Name()); } public property N: int { get { return this.n; } } public virtual method Name(): string { return "A"; } }
class B extends A { public override method Name(): string { return "B"; } }
function show(a: A): void { print(a.N); }
function main(args: string[]): int { let b: B = new B(); return 0; }
""", "1|B");

    [TestCase("", "print(\"a\" < \"b\");")]
    [TestCase("", "print(true < false);")]
    [TestCase("", "print(\"\\q\");")]
    [TestCase("", "print(\"\\0\");")]
    [TestCase("function f(): void { } function f(a: int): void { }", "")]
    [TestCase("class C { construct() { } construct(a: int) { } }", "")]
    [TestCase("class C { public method f(): void { } public static method f(): void { } }", "")]
    [TestCase("class C { public method f(): void { } } class D extends C { public method f(): void { } }", "")]
    [TestCase("class C { private method f(): void { } } class D extends C { public method f(): void { } }", "")]
    [TestCase("class C { field a: int = 1; } class D extends C { field a: int = 2; }", "")]
    [TestCase("class C { private virtual method f(): void { } }", "")]
    public void SpecifiedRules_Reject(string declarations, string body)
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            declarations + " function main(args: string[]): int { " + body + " return 0; }"));
}
