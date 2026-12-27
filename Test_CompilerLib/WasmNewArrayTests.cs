using Aloe.CommonLib.Exceptions;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0123: new T[n] and Array.fill, in the VM and direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string NewArrayTypes = """
enum Color { Red, Green }
enum Odd { One = 1 }
struct P { field x: int; field s: string = mark("i"); field c: Color; field d: decimal; }
struct Q { field p: P; field f: float; }
interface Shape { property Area: int { get; } }
class Sq implements Shape {
    field n: int;
    construct(n: int) { this.n = n; }
    public property Area: int { get { return this.n; } }
}
class Row { field a: int[] = new int[2]; public property A: int[] { get { return this.a; } } }
exception Bad { }
function mark(s: string): string { print("mark"); return s; }
function len(n: int): int { print("len"); return n; }
function size(a: int[]): int { return a.Length; }
function show(n: int): void { try { print(size(new int[n])); } catch (ArgumentException) { print("bad"); } }

""";

    [TestCase("var a = new int[3]; a[1] = 5; foreach (x in a) { print(x); }", "0|5|0", TestName = "NewArray_Int")]
    [TestCase("var b = new bool[1]; print(b[0]); var y = new byte[2]; print(y[1]); var c = new char[1]; print(c[0] == '\\0'); " +
        "var f = new float[2]; print(f[1]); var d = new decimal[1]; print(d[0]); var s = new string[2]; print(\"[\" + s[1] + \"]\"); print(s.Length);",
        "false|0|true|0|0|[]|2", TestName = "NewArray_Primitives")]
    [TestCase("var e = new Color[2]; print(e[1] == Color.Red); Array.fill(e, Color.Green); print(e[0] == Color.Green);", "true|true", TestName = "NewArray_Enum")]
    [TestCase("var q = new Q[len(2)]; print(q[0].p.s); q[0].p.x = 4; print(q[0].p.x); print(q[1].p.x); print(q[1].p.c == Color.Red); print(q[1].p.d); print(q[1].f);",
        "len|mark|i|4|0|true|0|0", TestName = "NewArray_StructValuesAreIndependent")]
    [TestCase("var a = new Shape[2]; print(a[0] == invalid); var s = new Sq(4); a[0] = s; print(a[0].Area); print(a[1] == invalid); Array.fill(a, s); print(a[1].Area); print(a[1] == a[0]);",
        "true|4|true|4|true", TestName = "NewArray_References")]
    [TestCase("var o = new object[1]; print(o[0] == invalid); var i = new Integer[2]; print(i[1] == invalid); Array.fill(i, new Integer(3)); print(i[1].ToInt());",
        "true|true|3", TestName = "NewArray_ObjectsAndBoxes")]
    [TestCase("var b = new Sq[1]; try { print(b[0].Area); } catch (InvalidReferenceException) { print(\"invalid\"); }", "invalid", TestName = "NewArray_UseOfInvalidElement")]
    [TestCase("var g = new int[2][]; print(g[0] == invalid); g[0] = new int[3]; g[0][1] = 8; print(g[0][1]); try { print(g[1][0]); } catch (InvalidReferenceException) { print(\"invalid\"); } " +
        "var row = new int[1]; Array.fill(g, row); g[0][0] = 6; print(g[1][0]);", "true|8|invalid|6", TestName = "NewArray_ArrayOfArrays")]
    [TestCase("var r = new Row(); Array.fill(r.A, 3); print(r.A[1]); var a = [1]; a = new int[size(a) + 1]; print(a.Length); let t: (int) -> int = (n: int) => size(new int[n]); print(t(6));",
        "3|2|6", TestName = "NewArray_Places")]
    [TestCase("show(0); show(-1); show(16777217); var a = new int[0]; Array.fill(a, 1); print(a.Length);", "0|bad|bad|0", TestName = "NewArray_Lengths")]
    [TestCase("try { var a = new int[-1]; } catch (e) { print(e.TypeName + \": \" + e.Message); }", "ArgumentException: Array length must be within 0..16777216.", TestName = "NewArray_LengthMessage")]
    [TestCase("var a = [1, 2, 3]; let b: int[] = a; Array.fill(a, len(9)); print(b[2]); var y = new byte[2]; Array.fill(y, 7); print(y[1]); var c = ['a']; Array.fill(c, 'z'); print(c[0]); " +
        "var f = [1.5]; Array.fill(f, 2.5); print(f[0]); var d = [1.0:d]; Array.fill(d, 2.50:d); print(d[0]); var s = [\"a\", \"b\"]; Array.fill(s, \"q\"); print(s[1]); var b2 = [false]; Array.fill(b2, true); print(b2[0]);",
        "len|9|7|z|2.5|2.50|q|true", TestName = "ArrayFill_Primitives")]
    [TestCase("var p = new P[2]; Array.fill(p, P { x: 3, s: \"z\", c: Color.Green, d: 1.5:d }); p[0].x = 1; print(p[1].x); print(p[1].s); print(p[1].d);", "mark|3|z|1.5", TestName = "ArrayFill_Struct")]
    public void NewArraysMatchVm(string body, string expected)
        => AssertVmAndWasm(NewArrayTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    [TestCase("var a = new int[];", "requires the number of elements")]
    [TestCase("var a = new int[2][3];", "Only the first length can be given")]
    [TestCase("var a = new Odd[1];", "has no member with the value 0")]
    [TestCase("var a = new Bad[1];", "has no first value for 'Bad'")]
    [TestCase("var a = new int[\"x\"];", "Type mismatch")]
    [TestCase("var a = new int[1.5];", "Type mismatch")]
    [TestCase("var a = new Missing[1];", "'Missing'")]
    [TestCase("let a: string[] = new int[1];", "Type mismatch")]
    [TestCase("Array.fill([1], \"x\");", "Type mismatch")]
    [TestCase("Array.fill(new Shape[1], new Row());", "Type mismatch")]
    [TestCase("Array.fill(1, 2);", "must be an array")]
    [TestCase("let l: int() = (1, 2); Array.fill(l, 3);", "must be an array")]
    [TestCase("var x = Array.fill([1], 2);", "returns no value")]
    [TestCase("Array.sort([1]);", "its only static member is fill")]
    [TestCase("Array.fill();", "takes an array and a value")]
    [TestCase("Array.fill([1]);", "takes an array and a value")]
    [TestCase("Array.fill([1], 2, 3);", "takes an array and a value")]
    public void NewArraysAndFill_Reject(string body, string message)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            NewArrayTypes + "function main(args: string[]): int { " + body + " return 0; }"))!.Message, Does.Contain(message));

    [Test]
    public void ArrayFill_RejectedInPropertyGetters()
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "class C { field a: int[] = [1]; public property N: int { get { Array.fill(this.a, 2); return 1; } } } function main(args: string[]): int { return 0; }"))!.Message,
            Does.Contain("Property getters"));

    [Test]
    public void UserTypeNamedArray_KeepsItsMembers()
        => AssertVmAndWasm("class Array { public static method fill(a: int, b: int): int { return a + b; } } " +
            "function main(args: string[]): int { print(Array.fill(1, 2)); return 0; }", "3");
}
