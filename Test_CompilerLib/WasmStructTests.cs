namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0091 (13c-1): struct values behave the same in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string StructTypes = """
struct Point {
    field x: int; field y: int;
    construct(x: int, y: int) { this.x = x; this.y = y; }
    public property Sum: int { get { return this.x + this.y; } }
    method shifted(delta: int): Point { return Point { x: this.x + delta, y: this.y + delta }; }
    method report(value: int): void { print(value); }
}
struct Mixed { field f: float; field b: bool; field c: char; field s: string; field p: Point; }
function move(point: Point): Point { with (point) { .x = .x + 1; } return point; }
""";

    [TestCase("var p = Point { x: 1, y: 2 }; print(p.x); print(p.y); print(p.Sum);", TestName = "WasmStruct_LiteralAndProperty")]
    [TestCase("var p = new Point(3, 4); var q = p; q.x = 10; print(p.x); print(q.x);", TestName = "WasmStruct_CopyOnAssignment")]
    [TestCase("var p = Point { x: 1, y: 2 }; var q = move(p); print(p.x); print(q.x);", TestName = "WasmStruct_CopyThroughCall")]
    [TestCase("var p = Point { x: 10, y: 20 }; with (p) { .x = .x + 1; .report(.Sum); print(.shifted(1).Sum); }", TestName = "WasmStruct_WithAndMethods")]
    [TestCase("var m = Mixed { f: 1.5, b: true, c: 'z', s: \"hi\", p: Point { x: 7, y: 8 } }; print(m.f); print(m.b); print(m.c); print(m.s); print(m.p.y); m.p.x = 9; print(m.p.x);", TestName = "WasmStruct_FieldKindsAndNesting")]
    [TestCase("var x = 5; var p = Point { x: x * 2, y: x + 1 }; print(p.Sum);", TestName = "WasmStruct_ExpressionFields")]
    public void StructsMatchInVmAndDirectWasm(string body)
        => AssertTaskParity(StructTypes + "function main(args: string[]): int { " + body + " return 0; }");
}
