namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0107: struct property setters and field-by-field comparison, in the VM and direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string SetterTypes = """
enum Color { Red = 0, Blue = 1 }
exception Bad { }
struct Pt {
    field x: int; field y: int;
    public property X: int { get { return this.x; } set { this.x = value; } }
    public property Twice: int { get { return this.x * 2; } set { if (value < 0) { return; } this.x = value; this.x = this.x / 2; } }
    public property Checked: int { get { return this.y; } set { this.x = 99; if (value > 10) { throw Bad { Message: "big" }; } this.y = value; } }
    public property Empty: int { get { return 0; } set { } }
}
struct Box {
    field p: Pt; field c: Color; field b: byte; field d: decimal; field f: float; field h: char; field t: bool;
    public property P: Pt { get { return this.p; } set { this.p = value; } }
    public property Px: int { get { return this.p.x; } set { this.p.X = value; this.p.y = this.p.y + 1; } }
    public property C: Color { get { return this.c; } set { this.c = value; } }
    public property B: byte { get { return this.b; } set { this.b = value; } }
    public property D: decimal { get { return this.d; } set { this.d = value; } }
    public property F: float { get { return this.f; } set { this.f = value; } }
    public property H: char { get { return this.h; } set { this.h = value; } }
    public property T: bool { get { return this.t; } set { this.t = value; } }
}
function next(): int { print("next"); return 6; }
function box(): Box { return Box { p: Pt { x: 1, y: 2 }, c: Color.Red, b: 1, d: 1.0:d, f: 0.5, h: 'a', t: false }; }

""";

    [TestCase("var p = Pt { x: 1, y: 2 }; p.X = 5; print(p.X); print(p.x); print(p.y);", "5|5|2", TestName = "StructSetter_Local")]
    [TestCase("var p = Pt { x: 1, y: 2 }; var q = p; q.X = 5; print(p.x); print(q.x);", "1|5", TestName = "StructSetter_CopiesStayIndependent")]
    [TestCase("var p = Pt { x: 1, y: 2 }; p.Twice = 8; print(p.x); p.Twice = -1; print(p.x); p.Empty = 3; print(p.x);", "4|4|4", TestName = "StructSetter_ReturnAndEmptyBody")]
    [TestCase("var p = Pt { x: 1, y: 2 }; p.X = next() + p.x; print(p.x);", "next|7", TestName = "StructSetter_ValueOnce")]
    [TestCase("var p = Pt { x: 1, y: 2 }; try { p.Checked = 11; } catch (e: Exception) { print(e.TypeName); } print(p.x); print(p.y); p.Checked = 7; print(p.x); print(p.y);", "Bad|1|2|99|7", TestName = "StructSetter_ExceptionKeepsValue")]
    [TestCase("var b = box(); b.p.X = 7; print(b.p.x); print(b.p.y); b.Px = 8; print(b.p.x); print(b.p.y); b.P = Pt { x: 3, y: 4 }; print(b.Px); print(b.P.Twice);", "7|2|8|3|3|6", TestName = "StructSetter_Nested")]
    [TestCase("var b = box(); b.C = Color.Blue; b.B = 200; b.D = 2.50:d; b.F = 1.25; b.H = 'z'; b.T = true; print(b.C == Color.Blue); print(b.B); print(b.D); print(b.F); print(b.H); print(b.T);", "true|200|2.50|1.25|z|true", TestName = "StructSetter_AllTypes")]
    [TestCase("var p = Pt { x: 1, y: 2 }; var b = box(); with (p, b) { .X = 9; .p.X = 4; print(.X); print(.Px); } print(p.x); print(b.p.x);", "9|4|9|4", TestName = "StructSetter_With")]
    [TestCase("var p = Pt { x: 1, y: 2 }; foreach (i in [1, 2, 3]) { p.X = p.X + i; } while (p.X < 10) { p.X = p.X + 2; } print(p.x);", "11", TestName = "StructSetter_Loops")]
    public void StructSettersMatchVm(string body, string expected)
        => AssertVmAndWasm(SetterTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    // Decision 0094: a lambda cannot change what it captured, and a field assignment changes the struct variable.
    [TestCase("p.x = 5;", TestName = "CapturedStruct_Field")]
    [TestCase("p.X = 5;", TestName = "CapturedStruct_Setter")]
    [TestCase("with (p) { .x = 5; }", TestName = "CapturedStruct_WithField")]
    [TestCase("with (p) { .X = 5; }", TestName = "CapturedStruct_WithSetter")]
    [TestCase("let g: () -> void = () => { p.x = 5; }; g();", TestName = "CapturedStruct_NestedLambda")]
    [TestCase("b.p.x = 5;", "b", TestName = "CapturedStruct_NestedField")]
    [TestCase("b.p.X = 5;", "b", TestName = "CapturedStruct_NestedSetter")]
    public void CapturedStructFieldsAreReadOnly(string statement, string name = "p")
    {
        var source = SetterTypes + "function main(args: string[]): int { var p = Pt { x: 1, y: 2 }; var b = box(); " +
            "let f: () -> void = () => { " + statement + " }; f(); return 0; }";
        var message = $"Cannot write to const local '{name}'";
        Assert.That(() => new AloeCompiler().Compile(source), Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));
        Assert.That(() => new AloeCompiler().CompileForWasm(source), Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));
    }

    [TestCase("var p = Pt { x: 1, y: 2 }; let f: () -> int = () => { var q = p; q.x = 5; q.X = q.x + 1; with (q) { .y = 9; } return q.x + q.y + p.x; }; print(f()); print(p.x);", "16|1", TestName = "CapturedStruct_CopyIsWritable")]
    [TestCase("let f: (Pt) -> int = (p: Pt): int => { p.x = 5; p.X = p.x + 1; return p.x; }; var a = Pt { x: 1, y: 2 }; print(f(a)); print(a.x);", "6|1", TestName = "CapturedStruct_ParameterIsWritable")]
    [TestCase("var a = [Pt { x: 1, y: 2 }]; let f: () -> void = () => { a[0].x = 5; a[0].X = a[0].x + 1; }; f(); print(a[0].x);", "6", TestName = "CapturedStruct_ArrayElementIsWritable")]
    public void LambdaStructWritesThatStayAllowed(string body, string expected)
        => AssertVmAndWasm(SetterTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    private const string EqualityTypes = """
enum Color { Red = 0, Blue = 1 }
struct Empty { }
struct Pt { field x: int; field y: int; }
struct All { field i: int; field b: byte; field c: char; field f: float; field d: decimal; field t: bool; field s: string; field e: Color; field p: Pt; }
struct Other { field x: int; field y: int; }
function all(): All { return All { i: 1, b: 2, c: 'c', f: 0.5, d: 1.5:d, t: true, s: "s", e: Color.Red, p: Pt { x: 1, y: 2 } }; }
function make(x: int): Pt { print(x); return Pt { x: x, y: 0 }; }
class Holder { field p: Pt; construct(p: Pt) { this.p = p; } public method same(o: Pt): bool { return this.p == o; } public property Is32: bool { get { return this.p == Pt { x: 3, y: 2 }; } } }

""";

    [TestCase("var a = Pt { x: 1, y: 2 }; var b = Pt { x: 1, y: 2 }; print(a == b); print(a != b); b.y = 3; print(a == b); print(a != b); print(a == a);", "true|false|false|true|true", TestName = "StructEquality_Basic")]
    [TestCase("var a = all(); var b = all(); print(a == b); b.i = 2; print(a == b); b = all(); b.b = 3; print(a == b); b = all(); b.c = 'd'; print(a == b); b = all(); b.f = 0.25; print(a == b);", "true|false|false|false|false", TestName = "StructEquality_FieldTypes")]
    [TestCase("var a = all(); var b = all(); b.d = 1.50:d; print(a == b); b.d = 2.5:d; print(a == b); b = all(); b.t = false; print(a == b); b = all(); b.s = \"S\"; print(a == b); b = all(); b.e = Color.Blue; print(a == b); b = all(); b.p.y = 9; print(a == b); print(a != b);", "true|false|false|false|false|false|true", TestName = "StructEquality_MoreFieldTypes")]
    [TestCase("print(make(1) == make(1)); print(make(1) != make(2));", "1|1|true|1|2|true", TestName = "StructEquality_OperandsOnceLeftToRight")]
    [TestCase("print(Empty { } == Empty { }); print(Empty { } != Empty { });", "true|false", TestName = "StructEquality_Empty")]
    [TestCase("var a = Pt { x: 1, y: 2 }; if (a == Pt { x: 1, y: 2 } and not (a == Pt { x: 0, y: 2 })) { print(1); } while (a != Pt { x: 3, y: 2 }) { a.x = a.x + 1; } print(a.x); let h: Holder = new Holder(a); print(h.same(a)); print(h.Is32); let l: Pt[] = [a, Pt { x: 0, y: 0 }]; print(l[0] == a); print(l[1] == a);", "1|3|true|true|true|false", TestName = "StructEquality_InExpressions")]
    public void StructEqualityMatchesVm(string body, string? expected)
        => AssertVmAndWasm(EqualityTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    [TestCase("var b = box(); b.P.x = 1;", "returns a copy")]
    [TestCase("var p = Pt { x: 1, y: 2 }; p.X = \"a\";", "")]
    [TestCase("var p = Pt { x: 1, y: 2 }; p.Missing = 1;", "has no field 'Missing'")]
    public void StructSetter_InvalidAssignmentsAreRejected(string body, string message)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            SetterTypes + "function main(args: string[]): int { " + body + " return 0; }"))!.Message, Does.Contain(message));

    [TestCase("struct S { readonly field x: int; construct(x: int) { this.x = x; } public property X: int { get { return this.x; } set { this.x = value; } } }", "readonly struct field")]
    [TestCase("struct S { field x: int; public property X: int { get { return this.x; } } method set(): void { this.X = 1; } }", "read-only")]
    [TestCase("struct S { field x: int; public property X: int { get { return this.x; } set { return 1; } } }", "must use 'return;'")]
    [TestCase("struct S { field x: int; public property X: int { set { this.x = value; } } }", "must declare a getter")]
    [TestCase("struct S { field x: int; public property X: int { get { return this.x; } set { } set { } } }", "optional set")]
    [TestCase("struct S { field x: int; construct() { this.x = 1; this.X = 2; } public property X: int { get { return this.x; } set { this.x = value; } } }", "constructor")]
    public void StructSetter_InvalidDeclarationsAreRejected(string source, string message)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            source + " function main(args: string[]): int { return 0; }"))!.Message, Does.Contain(message));

    [TestCase("var a = Pt { x: 1, y: 2 }; var b = Other { x: 1, y: 2 }; print(a == b);", "same struct type")]
    [TestCase("var a = Pt { x: 1, y: 2 }; print(a < a);", "only == and !=")]
    [TestCase("var a = Pt { x: 1, y: 2 }; print(a == 1);", "same struct type")]
    [TestCase("try { print(1 / 0); } catch (e: Exception) { print(e == e); }", "cannot be compared")]
    [TestCase("let r: Result<int> = Result.Ok(1); print(r == r);", "cannot be compared")]
    public void StructEquality_InvalidComparisonsAreRejected(string body, string message)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            EqualityTypes + "function main(args: string[]): int { " + body + " return 0; }"))!.Message, Does.Contain(message));

    [Test]
    public void StructSetter_MayThrowForInterfaceFlow()
    {
        const string source = SetterTypes + """
interface I { method emit(): void; }
class C implements I { public method emit(): void { } }
class Plain { }
function main(args: string[]): int {
    var p = Pt { x: 1, y: 2 }; let marker: object = new C();
    if (marker is I) { try { p.Checked = 1; } catch { marker = new Plain(); } marker.emit(); }
    return 0;
}
""";
        Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!.Message,
            Does.Contain("Member call requires a statically known class instance"));
    }
}
