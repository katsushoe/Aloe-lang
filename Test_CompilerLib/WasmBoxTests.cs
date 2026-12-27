namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0091 (13c-1): boxes, object and invalid references behave the same in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string BoxTypes = """
class Node { field v: int; field next: Node; construct(v: int) { this.v = v; } public property V: int { get { return this.v; } } }
function identity(value: object): object { return value; }
function named(value: Integer): Integer { return value; }
""";

    [TestCase("let boxed: object = 42; var alias = identity(boxed); let first: int = boxed; var second = alias as int; print(first); print(second); print(boxed == alias);", TestName = "WasmBox_BoxAndCast")]
    [TestCase("let a: object = 1.5; let b: object = true; let c: object = 'q'; let d: object = \"text\"; print(a as float); print(b as bool); print(c as char); print(d as string);", TestName = "WasmBox_Kinds")]
    [TestCase("let boxed: object = 42; try { var s = boxed as string; print(s); } catch (e: InvalidCastException) { print(e.TypeName); print(e.Message); }", TestName = "WasmBox_WrongKind")]
    [TestCase("let boxed: object = 42; var v = boxed as int ifnot 7; var w = boxed as string ifnot \"none\"; print(v); print(w);", TestName = "WasmBox_TryCast")]
    [TestCase("let number: Integer = 42; let opaque: object = named(number); var recovered = opaque as Integer; var explicitBox = new Integer(42); print(recovered == number); print(explicitBox != number); print(recovered.ToInt());", TestName = "WasmBox_NamedBoxes")]
    [TestCase("var number = new Integer(40); let increment: object = 2; var enabled = new Boolean(true); if (enabled and number != invalid) { var total = number + increment; print(total); print(number == 40); }", TestName = "WasmBox_OperatorUnboxing")]
    [TestCase("let o: object = new Node(3); var n = o as Node; print(n.V); print(o is Node);", TestName = "WasmBox_ObjectHoldsClass")]
    [TestCase("var n = new Node(1); var alias = n; delete n; print(n == invalid); print(alias == invalid); print(alias.V);", TestName = "WasmBox_DeleteLocal")]
    [TestCase("var n: Node; print(n == invalid); n = new Node(5); print(n != invalid);", TestName = "WasmBox_UninitializedReference")]
    [TestCase("let boxed: object = 9; let value: int = unbox boxed; print(value); print(boxed == invalid);", TestName = "WasmBox_ConsumingUnbox")]
    [TestCase("var n: Node; try { print(n.V); } catch (e: InvalidReferenceException) { print(e.Message); }", TestName = "WasmBox_InvalidUse")]
    [TestCase("let nodes: Node[] = [new Node(1), new Node(2)]; nodes[1] = new Node(5); var total = 0; foreach (n in nodes) { total = total + n.V; } print(total); print(nodes.Length);", TestName = "WasmBox_ObjectArray")]
    [TestCase("let values: object[] = [42, \"Aloe\", true]; let first: int = values[0]; print(first); print(values[1] as string); print(values[2] as bool);", TestName = "WasmBox_ObjectElementArray")]
    [TestCase("let nodes: Node[] = [new Node(1), new Node(2)]; delete nodes[0]; print(nodes[0] == invalid); try { print(nodes[0].V); } catch (e: InvalidReferenceException) { print(e.TypeName); } try { print(nodes[2].V); } catch (e: IndexOutOfRangeException) { print(e.Message); }", TestName = "WasmBox_ObjectArrayInvalidate")]
    [TestCase("let boxes: Integer[] = [new Integer(3), new Integer(4)]; print(boxes[1].ToInt());", TestName = "WasmBox_NamedBoxArray")]
    public void BoxesMatchInVmAndDirectWasm(string body)
        => AssertTaskParity(BoxTypes + "function main(args: string[]): int { " + body + " return 0; }");
}
