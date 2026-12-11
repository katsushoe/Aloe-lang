using Aloe.CommonLib;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0075: field initializers on class and struct fields, readonly struct fields.
public sealed class FieldInitializerTests
{
    [Test]
    public void ClassInitializers_RunInDeclarationOrderBeforeTheConstructorBody()
    {
        var output = Run("""
function note(text: string, value: int): int { print(text); return value; }
class Box {
    field a: int = note("a", 1);
    readonly field b: int = note("b", 2);
    field name: string = "box";
    construct() { print("construct"); print(this.a + this.b); this.b = 20; }
    public property B: int { get { return this.b; } }
    public property Name: string { get { return this.name; } }
}
function main(args: string[]): int {
    var box = new Box();
    print(box.B);
    print(box.Name);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("a\nb\nconstruct\n3\n20\nbox\n"));
    }

    [Test]
    public void ClassWithoutConstructor_UsesInitializersAtNew()
    {
        var output = Run("""
enum Mode { Off, On }
class Settings {
    field count: int = 3 * 4;
    readonly field mode: Mode = Mode.On;
    field items: int[] = [1, 2, 3];
    public property Count: int { get { return this.count; } }
    public property IsOn: bool { get { return this.mode == Mode.On; } }
    public property First: int { get { return this.items[0]; } }
}
function main(args: string[]): int {
    var settings = new Settings();
    print(settings.Count);
    print(settings.IsOn);
    print(settings.First);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("12\ntrue\n1\n"));
    }

    [Test]
    public void Inheritance_RunsBaseInitializersAndConstructorBeforeDerivedOnes()
    {
        var output = Run("""
function note(text: string): int { print(text); return 0; }
class Base {
    field x: int = note("base field");
    construct() { print("base construct"); }
}
class Derived extends Base {
    field y: int = note("derived field");
    construct(n: int) { print("derived construct"); }
}
class Plain extends Base { field z: int = note("plain field"); }
function main(args: string[]): int {
    var d = new Derived(1);
    var p = new Plain();
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(
            "base field\nbase construct\nderived field\nderived construct\nbase field\nbase construct\nplain field\n"));
    }

    [Test]
    public void ClassInitializer_MayUseStaticFieldsOfItsClass_AndObjects()
    {
        var output = Run("""
class Part { field size: int = 7; public property Size: int { get { return this.size; } } }
class Holder {
    static field next: int = 41;
    field id: int = next + 1;
    field part: Part = new Part();
    public property Id: int { get { return this.id; } }
    public property PartSize: int { get { return this.part.Size; } }
}
function main(args: string[]): int {
    var holder = new Holder();
    print(holder.Id);
    print(holder.PartSize);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("42\n7\n"));
    }

    [Test]
    public void StructInitializers_ConstructorLiteralAndNew()
    {
        var output = Run("""
function note(text: string, value: int): int { print(text); return value; }
struct Point {
    field x: int = note("x", 1);
    field y: int = note("y", 2);
}
struct Size {
    field w: int = 5;
    readonly field h: int = 6;
    construct(w: int) { this.w = this.w + w; this.h = this.h * 2; }
}
function main(args: string[]): int {
    var a = new Point();
    print(a.x + a.y);
    var b = Point { y: note("given", 30) };
    print(b.x + b.y);
    var c = Point { x: 10, y: 20 };
    print(c.x + c.y);
    var s = new Size(1);
    print(s.w);
    print(s.h);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("x\ny\n3\ngiven\nx\n31\n30\n6\n12\n"));
    }

    [Test]
    public void ReadonlyStructFields_AreSetByConstructorAndLiteral()
    {
        var output = Run("""
struct Id {
    readonly field value: int;
    field label: string;
    construct(value: int) { this.value = value; this.value = this.value + 1; this.label = "id"; }
}
function main(args: string[]): int {
    var a = new Id(41);
    print(a.value);
    var b = Id { value: 7, label: "lit" };
    b.label = "changed";
    print(b.value);
    print(b.label);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("42\n7\nchanged\n"));
    }

    [TestCase("class C { field x: int = this.y; field y: int = 1; }", "cannot use this")]
    [TestCase("class C { field x: int = 1; field y: int = x; }", "Unknown local variable 'x'")]
    [TestCase("class C { field x: int = m(); private method m(): int { return 1; } }", "Unknown function or private instance method 'm'")]
    [TestCase("class C { field x: int = n; construct(n: int) { } }", "Unknown local variable 'n'")]
    [TestCase("class C { field x: int = \"text\"; }", "Type mismatch")]
    [TestCase("class C { field x: int = ; }", "needs an initializer value")]
    [TestCase("class C { field x: int; field y: int = 1; } function f(): void { var c = new C(); }", "without initializers but no constructor")]
    [TestCase("class C { field p: pipe<int> = pipe<int>(); }", "do not support pipe values")]
    [TestCase("class C { readonly field p: pipe<int>; }", "readonly class fields do not support pipe values")]
    [TestCase("struct S { field x: int = this.x; }", "cannot use this")]
    [TestCase("struct S { field x: int; field y: int = 1; } function f(): void { var s = new S(); }", "without initializers requires a constructor")]
    [TestCase("struct S { field x: int; field y: int = 1; } function f(): void { var s = S { y: 2 }; }", "every field exactly once")]
    [TestCase("exception Bad { field code: int = 1; }", "Exception fields do not support initializers")]
    [TestCase("exception Bad { readonly field code: int; }", "Exception fields cannot be readonly")]
    public void InvalidInitializers_AreRejected(string declarations, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            declarations + "\nfunction main(args: string[]): int { return 0; }"));
        Assert.That(error!.Message, Does.Contain(message));
    }

    [TestCase("function f(): void { var s = S { x: 1, inner: Inner { v: 1 } }; s.x = 2; }")]
    [TestCase("function f(): void { var s = S { x: 1, inner: Inner { v: 1 } }; s.inner.v = 2; }")]
    [TestCase("function f(): void { var s = S { x: 1, inner: Inner { v: 1 } }; with(s) { .x = 2; } }")]
    [TestCase("struct T { field s: S; construct() { this.s = S { x: 1, inner: Inner { v: 1 } }; this.s.x = 2; } }")]
    [TestCase("struct T { field i: Inner; construct() { this.i = Inner { v: 1 }; this.i.v = 2; } }")]
    public void ReadonlyStructFieldWritesOutsideTheConstructor_AreRejected(string code)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile("""
struct Inner { readonly field v: int; }
struct S { readonly field x: int; field inner: Inner; }
""" + "\n" + code + "\nfunction main(args: string[]): int { return 0; }"));
        Assert.That(error!.Message, Does.Contain("readonly struct field"));
    }

    [Test]
    public void OrdinaryStructFields_StayWritable()
    {
        var output = Run("""
struct Inner { field v: int; }
struct S { field x: int = 1; field inner: Inner = Inner { v: 2 }; }
function main(args: string[]): int {
    var s = new S();
    s.x = 10;
    s.inner.v = 20;
    print(s.x + s.inner.v);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("30\n"));
    }

    private static string Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder();
        var gate = new object();
        vm.OutputWriter = line => { lock (gate) output.AppendLine(line); };
        vm.RunFromEntryPoint();
        return output.ToString().Replace("\r\n", "\n");
    }
}
