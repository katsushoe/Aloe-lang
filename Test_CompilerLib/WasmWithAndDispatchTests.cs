namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0106: with blocks on objects and boxes, and calls on types that no class implements, in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string WithTypes = """
struct Pt { field x: int; }
class Node {
    field n: int; field f: float; field name: string; field p: Pt; field xs: int(); field next: Node;
    construct(n: int) { with (this) { .n = n; .f = 1.5; .name = "a"; .p = Pt { x: 3 }; .xs = (1, 2); .next = this; } }
    public property N: int { get { return this.n; } set { this.n = value; } }
    public property Name: string { get { with (this) { return .name; } } }
    public property Xs: int() { get { return this.xs; } }
    public property Next: Node { get { return this.next; } }
    public method add(v: int): int { with (this) { .n = .n + v; let p: Pt = .p; print(p.x); print(.f); return .n; } }
    public method put(v: int): void { with (this) { .n = v; } }
    public method bump(): void { with (this) { .n = .n + 100; } }
}
function make(): Node { print("make"); return new Node(7); }
function num(): Integer { print("num"); return 42; }

""";

    [TestCase("var a = new Node(1); with (a) { print(.N); .put(5); print(.N); a.N = 6; print(.N); print(.Name); }", "1|5|6|a", TestName = "WasmObjectWith_Properties")]
    [TestCase("var a = new Node(1); with (a) { let r: int = .add(4); print(r); .bump(); print(.N); print(.Xs.Length); }", "3|1.5|5|105|2", TestName = "WasmObjectWith_MethodsAndFields")]
    [TestCase("with (make()) { print(.N); .put(8); print(.N); }", "make|7|8", TestName = "WasmObjectWith_ReceiverOnce")]
    [TestCase("var a = new Node(1); var p = Pt { x: 6 }; with (a) { with (p) { print(.x); print(.N); } } with (a.Next) { .put(2); } print(a.N);", "6|1|2", TestName = "WasmObjectWith_Nested")]
    [TestCase("var a = new Node(1); let i: int = 0; while (a.N < 4) { with (a) { .put(.N + 1); if (.N == 3) { break; } } } print(a.N);", "3", TestName = "WasmObjectWith_LoopAndBreak")]
    [TestCase("var a = new Node(1); try { with (a) { .put(3); delete a; print(.N); } } catch (e: Exception) { print(e.TypeName); }", null, TestName = "WasmObjectWith_Deleted")]
    [TestCase("var a: Node; try { with (a) { print(.N); } } catch (e: Exception) { print(e.TypeName); }", "InvalidReferenceException", TestName = "WasmObjectWith_Invalid")]
    [TestCase("with (num()) { print(.ToInt()); print(.ToInt()); } with (new String(\"s\"), new Boolean(true)) { print(.ToString()); print(.ToBool()); }", "num|42|42|s|true", TestName = "WasmBoxWith_Boxes")]
    [TestCase("let o: object = 2; with (o as Integer) { print(.ToInt()); } with (new Decimal(1.5:d), new Float(0.5), new Byte(7), new Char('c')) { print(.ToDecimal()); print(.ToFloat()); print(.ToByte()); print(.ToChar()); }", "2|1.5|0.5|7|c", TestName = "WasmBoxWith_CastAndAllKinds")]
    public void WithBlocksOnObjectsMatchVm(string body, string? expected)
        => AssertVmAndWasm(WithTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    private const string UnimplementedTypes = """
struct Pt { field x: int; }
interface I {
    method go(a: int, s: string): int; method stop(): void; method text(): string; method real(): float; method dec(): decimal;
    method pt(): Pt; method list(): int(); method arr(): int[]; method self(): I;
    property P: int { get; set; } property Q: string { get; }
}
trait T { public method hi(): int { return 1; } }
function all(i: I): int {
    i.stop(); print(i.text()); print(i.real()); print(i.dec()); let p: Pt = i.pt(); print(p.x);
    let l: int() = i.list(); print(l.Length); let r: int[] = i.arr(); print(r[0]); let s: I = i.self(); i.P = i.P + 1; print(i.Q);
    if (i.go(1, "a") > 0) { return i.go(2, "b"); }
    return i.P + s.go(3, "c");
}
function arg(): int { print("arg"); return 1; }

""";

    [TestCase("print(1);", "1", TestName = "WasmUnimplemented_NotCalled")]
    [TestCase("var i: I; try { print(all(i)); } catch (e: Exception) { print(e.TypeName); }", "InvalidReferenceException", TestName = "WasmUnimplemented_VoidMethod")]
    [TestCase("var i: I; try { print(i.go(arg(), \"x\")); } catch (e: Exception) { print(e.TypeName); print(e.Message); }", null, TestName = "WasmUnimplemented_ValueMethodBeforeArguments")]
    [TestCase("var i: I; try { print(i.P); } catch (e: Exception) { print(e.TypeName); } try { i.P = arg(); } catch (e: Exception) { print(e.TypeName); }", null, TestName = "WasmUnimplemented_Properties")]
    [TestCase("var t: T; try { print(t.hi()); } catch (e: Exception) { print(e.TypeName); }", "InvalidReferenceException", TestName = "WasmUnimplemented_Trait")]
    [TestCase("let o: object = new Integer(1); print(o is I); try { let i: I = o as I; print(i.go(1, \"a\")); } catch (e: Exception) { print(e.TypeName); }", "false|InvalidCastException", TestName = "WasmUnimplemented_Cast")]
    public void CallsWithoutImplementersMatchVm(string body, string? expected)
        => AssertVmAndWasm(UnimplementedTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    /// <summary>The VM prints the expected lines (unless null), and direct WASM prints what the VM prints.</summary>
    private static void AssertVmAndWasm(string source, string? expected)
    {
        var output = new List<string>();
        var vm = QuietVm(new AloeCompiler().Compile(source));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(output, Is.Not.Empty);
        if (expected != null) Assert.That(string.Join("|", output), Is.EqualTo(expected));
        AssertTaskParity(source);
    }
}
