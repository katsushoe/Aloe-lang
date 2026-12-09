using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0089 (13a): class objects, interfaces, static fields and lock behave the same in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    [TestCase("let s: Shape = new Sq(3); print(s.area()); print(s.Name);", TestName = "WasmObj_InterfaceCall")]
    [TestCase("var c = new Circle(2.0); print(areaOf(c)); let s: Shape = c; print(s.Name);", TestName = "WasmObj_InterfaceParameter")]
    [TestCase("let a: Animal = new Dog(); print(a.speak()); print(a.N); var b = new Animal(); print(b.speak());", TestName = "WasmObj_VirtualCall")]
    [TestCase("print(Sq.bump()); print(Sq.bump()); print(Sq.Count); print(Sq.Label); print(Sq.Ratio);", TestName = "WasmObj_StaticFields")]
    [TestCase("let s: Shape = new Sq(2); if (s is Sq) { print(1); } if (s is Circle) { print(2); } var q = s as Sq; print(q.area());", TestName = "WasmObj_TypeTestAndCast")]
    [TestCase("let s: Shape = new Sq(2); try { var c = s as Circle; print(c.Name); } catch (e: InvalidCastException) { print(e.TypeName); print(e.Message); }", TestName = "WasmObj_FailedCast")]
    [TestCase("var a = new Node(1); var b = new Node(2); a.link(b); var n = a.Next; print(n.V);", TestName = "WasmObj_ReferenceField")]
    [TestCase("var a = new Node(1); var n = a.Next; try { print(n.V); } catch (e: InvalidReferenceException) { print(e.TypeName); print(e.Message); }", TestName = "WasmObj_InvalidReference")]
    [TestCase("var f = new Flags(); print(f.B); print(f.C); print(f.Y); print(f.F);", TestName = "WasmObj_ScalarFields")]
    [TestCase("hello(new Player()); hello(new Other()); var p = new Player(); p.greet();", TestName = "WasmObj_TraitView")]
    [TestCase("var a = new Node(1); lock (a) { print(a.V); } print(lockedValue(a));", TestName = "WasmObj_Lock")]
    [TestCase("var a = new Node(1); var n = a.Next; try { lock (n) { print(1); } } catch (e: InvalidReferenceException) { print(e.Message); }", TestName = "WasmObj_LockInvalidTarget")]
    public void ObjectsMatchInVmAndDirectWasm(string body)
    {
        var source = ObjectProgram(body);
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var expected = new List<string>();
        vm.OutputWriter = expected.Add;
        vm.RunFromEntryPoint();
        Assert.That(vm.Pop().AsInt, Is.EqualTo(42));
        Assert.That(expected, Is.Not.Empty);
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source)));
        using var actual = RunNode(module, Host);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("42"));
        Assert.That(actual.RootElement.GetProperty("output").EnumerateArray().Select(v => v.GetString()), Is.EqualTo(expected));
    }

    [TestCase("let s: Shape = new Sq(2); var c = s as Circle; print(c.Name);")]
    [TestCase("var a = new Node(1); var n = a.Next; print(n.V);")]
    [TestCase("var e = new Empty(); print(e.S);")]
    public void UncaughtObjectFailuresFailInVmAndTrapInDirectWasm(string body)
    {
        var source = ObjectProgram(body);
        Assert.That(() => QuietVm(new AloeCompiler().Compile(source)).RunFromEntryPoint(), Throws.Exception);
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source), Host);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
    }

    [TestCase("class P { field v: int; construct() { this.v = 1; } public property V: int { get { return this.v; } set { this.v = value; } } } function main(args: string[]): int { return 0; }")]
    [TestCase("struct Pt { field x: int; } function main(args: string[]): int { return 0; }")]
    public void UnsupportedObjectFeaturesAreRejectedForDirectWasm(string source)
        => Assert.That(() => new AloeCompiler().CompileForWasm(source), Throws.InstanceOf<AloeCompileException>());

    private static string ObjectProgram(string body) => $$"""
interface Shape { method area(): int; property Name: string { get; } }
class Sq implements Shape {
    field s: int;
    static field count: int = 0;
    static field label: string = "squares";
    static field ratio: float = 1.5;
    construct(n: int) { this.s = n; }
    public method area(): int { return this.s * this.s; }
    public property Name: string { get { return "sq"; } }
    public static property Count: int { get { return count; } }
    public static property Label: string { get { return label; } }
    public static property Ratio: float { get { return ratio; } }
    public static method bump(): int { count = count + 1; return count; }
}
class Circle implements Shape {
    field r: float;
    construct(r: float) { this.r = r; }
    public method area(): int { return to_int(this.r * this.r * 3.0); }
    public property Name: string { get { return "circle"; } }
}
class Animal {
    field name: string;
    construct() { this.name = "animal"; }
    public virtual method speak(): string { return "..."; }
    public property N: string { get { return this.name; } }
}
class Dog extends Animal {
    public override method speak(): string { return "woof"; }
}
class Node {
    field next: Node;
    field v: int;
    construct(v: int) { this.v = v; }
    public property V: int { get { return this.v; } }
    public property Next: Node { get { return this.next; } }
    public method link(n: Node): void { this.next = n; }
}
class Flags {
    field b: bool;
    field c: char;
    field y: byte;
    field f: float;
    construct() { this.b = true; this.c = 'x'; this.y = 200; this.f = 0.25; }
    public property B: bool { get { return this.b; } }
    public property C: char { get { return this.c; } }
    public property Y: byte { get { return this.y; } }
    public property F: float { get { return this.f + this.f; } }
}
trait Named { require method name(): string; method label(): string { return this.name(); } }
trait Greeter with Named { public method greet(): void { print(this.label()); } }
class Player with Greeter { private method name(): string { return "player"; } }
class Other with Greeter { private method name(): string { return "other"; } }
function hello(value: Greeter): void { value.greet(); }
class Empty { field s: string; construct() { } public property S: string { get { return this.s; } } }
function areaOf(s: Shape): int { return s.area(); }
function lockedValue(n: Node): int { lock (n) { return n.V + 1; } }
function main(args: string[]): int { {{body}} return 42; }
""";
}
