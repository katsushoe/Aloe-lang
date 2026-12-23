namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0108: property assignment in with blocks on objects, and with blocks on interface and trait values.</summary>
public sealed partial class WasmPrintTests
{
    private const string WithTargetTypes = """
struct Pt { field x: int; }
interface Named { property Name: string { get; } }
interface Item extends Named { property N: int { get; set; } property Xs: int[] { get; } property Next: Item { get; } method add(v: int): int; method put(v: int): void; }
trait Greets { require method who(): string; public method hello(): string { return "hi " + this.who(); } public method shout(): void { print(this.who() + "!"); } }
class Node implements Item with Greets {
    field n: int; field name: string; field xs: int[]; field b: byte; field Same: int;
    construct(n: int) { this.n = n; this.name = "a"; this.xs = [1, 2]; this.b = 1; this.Same = 0; }
    public property N: int { get { return this.n; } set { print("set"); this.n = value; } }
    public property B: byte { get { return this.b; } set { this.b = value; } }
    public property Same: int { get { return this.Same; } set { this.Same = value * 10; } }
    public property Name: string { get { return this.name; } }
    public property Xs: int[] { get { return this.xs; } }
    public property Next: Item { get { return this; } }
    public method add(v: int): int { return this.n + v; }
    public method put(v: int): void { with (this) { .N = v; } }
    public method keep(v: int): void { with (this) { .Same = v; } }
    public method who(): string { return this.name; }
}
class Other implements Named { public property Name: string { get { return "other"; } } }
class Bad { field k: int; construct() { this.k = 0; } public property K: int { get { return this.k; } set { this.k = value; var z = 1 / (value - value); } } }
class Child extends Bad { }
function make(): Item { print("make"); return new Node(7); }
function value(v: int): int { print("value"); return v; }

""";

    [TestCase("var a = new Node(1); with (a) { .N = 5; print(.N); .N = .N + 1; .B = 255; print(.B); } print(a.N);", "set|5|set|255|6", TestName = "WithProperty_Assign")]
    [TestCase("var a = new Node(1); a.put(8); print(a.N);", "set|8", TestName = "WithProperty_This")]
    [TestCase("var a = new Node(1); a.keep(3); print(a.Same); with (a) { .Same = 3; } print(a.Same);", "3|30", TestName = "WithProperty_FieldPrecedenceInsideTheClass")]
    [TestCase("var a = new Node(1); own (a) { .Same = 3; .N = 4; print(.N); } print(a.Same);", "set|4|3", TestName = "WithProperty_OwnBlockKeepsTheField")]
    [TestCase("with (new Child()) { try { .K = value(4); } catch { print(\"caught\"); } print(.K); }", "value|caught|4", TestName = "WithProperty_InheritedSetterThrows")]
    [TestCase("var p = Pt { x: 1 }; var a = new Node(1); with (a, p) { .x = 9; .N = .x; } print(a.N); print(p.x);", "set|9|9", TestName = "WithProperty_MixedTargets")]
    [TestCase("var a = new Node(1); var b = a; with (a) { delete a; .N = value(2); print(.N); } print(b.N);", "value|set|2|2", TestName = "WithProperty_KeepsTheTargetAfterDelete")]
    [TestCase("var a: Node; with (a) { try { .N = value(2); } catch (e: Exception) { print(e.TypeName); } }", "InvalidReferenceException", TestName = "WithProperty_InvalidBeforeTheValue")]
    [TestCase("with (make()) { .N = 3; print(.N); print(.add(4)); .put(6); print(.N); print(.Name); print(.Xs[1]); .Xs[1] = 5; print(.Xs[1]); print(.Next.N); }", "make|set|3|7|set|6|a|2|5|6", TestName = "WithInterface_Members")]
    [TestCase("let i: Item = new Node(1); with (i) { i = new Node(2); print(.N); } print(i.N);", "1|2", TestName = "WithInterface_KeepsTheTarget")]
    [TestCase("let n: Named = new Other(); with (n) { print(.Name); } n = new Node(1); with (n) { print(.Name); with (n as Item) { .N = 4; print(.N); print(.Name); } }", "other|a|set|4|a", TestName = "WithInterface_DispatchAndNested")]
    [TestCase("let g: Greets = new Node(1); with (g) { print(.hello()); .shout(); }", "hi a|a!", TestName = "WithInterface_Trait")]
    [TestCase("var i: Item; try { with (i) { .N = value(1); } } catch (e: Exception) { print(e.TypeName); } try { with (i) { .put(value(1)); } } catch (e: Exception) { print(e.TypeName); }", "InvalidReferenceException|InvalidReferenceException", TestName = "WithInterface_Invalid")]
    [TestCase("let v: object = new Node(1); if (v is Item) { with (v) { .N = 5; print(.N); print(v.add(2)); } }", "set|5|7", TestName = "WithInterface_NarrowedObject")]
    public void WithBlocksOnPropertiesAndInterfacesMatchVm(string body, string? expected)
        => AssertVmAndWasm(WithTargetTypes + "function main(args: string[]): int { " + body + " return 0; }", expected);

    [TestCase("var a = new Node(1); with (a) { .Name = \"b\"; }", "Cannot assign a getter-only property.")]
    [TestCase("var a = new Node(1); with (a) { .N = \"b\"; }", "Type mismatch: expected Int")]
    [TestCase("var a = new Node(1); with (a) { .n = 2; }", "is private to its declaring class")]
    [TestCase("let i: Item = new Node(1); with (i) { .Name = \"b\"; }", "Cannot assign a getter-only property.")]
    [TestCase("let i: Item = new Node(1); with (i) { .put = 1; }", "'Item.put' is not a property.")]
    [TestCase("let i: Item = make(); with (i) { .Same = 1; }", "Field assignment requires an instance with context.")]
    [TestCase("let i: Item = new Node(1); with (i) { .N = true; }", "Type mismatch: expected Int")]
    [TestCase("let i: Item = new Node(1); with (i) { .add(1); }", "Ignoring a non-void method result")]
    [TestCase("let i: Item = new Node(1); with (i) { print(.put); }", "is not a property contract")]
    [TestCase("let i: Item = new Node(1); with (i) { .N.x = 1; }", "Nested with field assignment is supported only for struct values.")]
    [TestCase("let i: Item = new Node(1); var a = new Node(2); with (i, a) { .N = 1; }", "Ambiguous with member 'N'")]
    [TestCase("with (Item) { .N = 1; }", "Item")]
    [TestCase("let o: object = new Node(1); with (o) { .N = 1; }", "Instance with requires a statically known class, interface, trait or named box instance.")]
    public void WithBlocksRejectInvalidPropertyAndInterfaceUse(string body, string message)
    {
        var error = Assert.Catch<Exception>(() =>
            new AloeCompiler().Compile(WithTargetTypes + "function main(args: string[]): int { " + body + " return 0; }"));
        Assert.That(error!.Message, Does.Contain(message));
    }
}
