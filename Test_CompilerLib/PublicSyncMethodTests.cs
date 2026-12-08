using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0088 step 5a: public methods without async run at the call site and may return values.</summary>
public sealed class PublicSyncMethodTests
{
    private static string Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        return string.Join(",", output);
    }

    [Test]
    public void PublicMethods_ReturnValues_AndTakeObjectArguments()
        => Assert.That(Run("""
class Counter {
    field n: int = 0;
    construct() { }
    public method add(k: int): int { this.n = this.n + k; return this.n; }
    public method total(): int { return this.n; }
    public method copyFrom(other: Counter): void { this.n = other.total(); }
    public method label(prefix: string): string { return prefix + "!"; }
}
function main(args: string[]): int {
    var a = new Counter();
    var b = new Counter();
    print(a.add(2));
    print(a.add(3) * 10);
    b.copyFrom(a);
    print(b.total());
    print(b.label("b"));
    return 0;
}
"""), Is.EqualTo("2,50,5,b!"));

    [Test]
    public void PublicMethods_RunAtOnce_InOrder()
        => Assert.That(Run("""
class Log {
    construct() { }
    public method write(text: string): void { print(text); }
}
function main(args: string[]): int {
    var log = new Log();
    print("before");
    log.write("inside");
    print("after");
    return 0;
}
"""), Is.EqualTo("before,inside,after"), "no CallBuffer: the call runs before the next statement");

    [Test]
    public void VirtualAndOverride_DispatchOnTheRuntimeClass()
        => Assert.That(Run("""
class Shape {
    construct() { }
    public virtual method area(): int { return 0; }
    public method describe(): int { return this.area() + 100; }
}
class Square extends Shape {
    field side: int = 0;
    construct(side: int) { this.side = side; }
    public override method area(): int { return this.side * this.side; }
}
function main(args: string[]): int {
    let shape: Shape = new Square(3);
    print(shape.area());
    print(shape.describe());
    let plain: Shape = new Shape();
    print(plain.area());
    return 0;
}
"""), Is.EqualTo("9,109,0"));

    [Test]
    public void InterfaceOperations_WithResults_AreSynchronous()
        => Assert.That(Run("""
interface Priced { method price(count: int): int; }
class Apple implements Priced { construct() { } public method price(count: int): int { return count * 3; } }
class Melon implements Priced { construct() { } public method price(count: int): int { return count * 10; } }
function total(items: Priced[]): int {
    var sum = 0;
    foreach (item in items) { sum = sum + item.price(2); }
    return sum;
}
function main(args: string[]): int {
    let items: Priced[] = [new Apple(), new Melon()];
    print(total(items));
    return 0;
}
"""), Is.EqualTo("26"));

    [Test]
    public void VoidInterfaceOperations_MixAsyncAndSynchronousImplementations()
        => Assert.That(Run("""
interface Sink { method put(text: string): void; }
class Now implements Sink { construct() { } public method put(text: string): void { print("now " + text); } }
class Later implements Sink { construct() { } public async method put(text: string): void { print("later " + text); } }
function main(args: string[]): int {
    let sinks: Sink[] = [new Later(), new Now()];
    foreach (sink in sinks) { sink.put("x"); }
    print("queued");
    tick();
    return 0;
}
"""), Is.EqualTo("now x,queued,later x"), "until step 5b an async implementation is still enqueued");

    [Test]
    public void TraitPublicMethods_AreSynchronous()
        => Assert.That(Run("""
trait Doubler { public method twice(value: int): int { return value * 2; } }
class Box with Doubler { construct() { } }
function main(args: string[]): int {
    var box = new Box();
    print(box.twice(21));
    return 0;
}
"""), Is.EqualTo("42"));

    [Test]
    public void StaticMethods_TakeAndReturnObjects()
        => Assert.That(Run("""
class Point {
    field x: int = 0;
    construct(x: int) { this.x = x; }
    public method value(): int { return this.x; }
    public static method shifted(p: Point, by: int): Point { return new Point(p.value() + by); }
}
function main(args: string[]): int {
    var p = Point.shifted(new Point(1), 4);
    print(p.value());
    return 0;
}
"""), Is.EqualTo("5"));

    [TestCase("class B { construct() { } public virtual async method f(): void { } } class C extends B { construct() { } public override method f(): void { } }", "must match whether the inherited method is async")]
    [TestCase("class C { construct() { } public async method f(): int { return 1; } }", "must return void")]
    [TestCase("interface I { method f(): int; } class C implements I { construct() { } public async method f(): int { return 1; } }", "")]
    [TestCase("interface I { method f(): int; } class C implements I { construct() { } private method f(): int { return 1; } }", "must provide public method 'f'")]
    public void InvalidDeclarations_AreRejected(string declarations, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(declarations + "\nfunction main(args: string[]): int { return 0; }"));
        Assert.That(error!.Message, Does.Contain(message));
    }
}
