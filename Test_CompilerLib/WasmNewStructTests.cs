namespace Aloe.CompilerLib.Tests;

/// <summary>new S() for a struct without a constructor whose fields all have initializers (decision 0075), in the VM and direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string NewStructTypes = """
struct S { field x: int = mark(1); field s: string = "s"; field d: decimal = 1.5:d; }
struct Outer { field a: S = new S(); field n: int = mark(2); }
struct Empty { }
class Holder {
    field f: S = new S();
    field g: S;
    construct() { this.g = new S(); }
    public property F: S { get { return this.f; } }
    public property G: S { get { return this.g; } }
}
function mark(n: int): int { print("mark"); return n; }
function read(s: S): string { return s.s; }
function make(): S { return new S(); }

""";

    [TestCase("var a = new S(); var b = new S(); a.x = 5; print(a.x); print(b.x); print(b.s); print(b.d);", "mark|mark|5|1|s|1.5", TestName = "NewStruct_Values")]
    [TestCase("print(read(new S())); let m: S = make(); print(m.x);", "mark|s|mark|1", TestName = "NewStruct_ArgumentAndReturn")]
    [TestCase("var o = new Outer(); print(o.a.x); print(o.n);", "mark|mark|1|2", TestName = "NewStruct_NestedInitializer")]
    [TestCase("var h = new Holder(); let f: S = h.F; let g: S = h.G; print(f.x + g.x);", "mark|mark|2", TestName = "NewStruct_ClassFieldAndConstructor")]
    [TestCase("var i = 0; var t = 0; while (i < 3) { let s: S = new S(); t = t + s.x; i = i + 1; } print(t);", "mark|mark|mark|3", TestName = "NewStruct_Loop")]
    [TestCase("let a: S[] = [new S(), S { x: 4 }]; print(a[0].x + a[1].x); let f: () -> string = () => read(new S()); print(f());", "mark|5|mark|s", TestName = "NewStruct_ArrayAndLambda")]
    [TestCase("var e = new Empty(); print(new S() == new S());", "mark|mark|true", TestName = "NewStruct_EmptyAndEquality")]
    public void NewStructsMatchVm(string body, string expected)
        => AssertVmAndWasm(NewStructTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);
}
