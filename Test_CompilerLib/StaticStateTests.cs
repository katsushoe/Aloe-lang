using Aloe.CommonLib;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0069: the static state of a type follows the Object state model.
public sealed class StaticStateTests
{
    [Test]
    public void InitializersRunBeforeMainInDeclarationOrder_AndPropertiesReadAndWrite()
    {
        var output = Run("""
enum Mode { Window, Full }
class First {
    static field order: int = 1;
    public static property Order: int { get { return order; } }
}
class Config {
    static field count: int = 1 + 2;
    static readonly field name: string = "app";
    static field mode: Mode = Mode.Full;
    public static property Count: int { get { return count; } set { count = value; } }
    public static property Name: string { get { return name; } }
    public static property IsFull: bool { get { return mode == Mode.Full; } }
}
function main(args: string[]): int {
    print(First.Order);
    print(Config.Count);
    Config.Count = 10;
    print(Config.Count);
    print(Config.Name);
    print(Config.IsFull);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("1\n3\n10\napp\ntrue\n"));
    }

    [Test]
    public void DuringATick_OthersReadCommittedValues_AndTheTypeSeesItsLatestValues()
    {
        var output = Run("""
class Counter {
    static field total: int = 0;
    public static property Total: int { get { return total; } }
    public static method add(n: int): void { total = total + n; }
}
class Reader { public method read(): void { print(Counter.Total); } }
function main(args: string[]): int {
    Counter.add(5);
    Counter.add(3);
    var reader = new Reader();
    reader.read();
    tick();
    print(Counter.Total);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("8\n8\n"));
    }

    [Test]
    public void FailedTick_KeepsStaticWrites()
    {
        var output = Run("""
exception Broken { }
class Counter {
    static field total: int = 1;
    public static property Total: int { get { return total; } }
    public static method breakAfterWrite(): void { total = 99; throw Broken { Message: "x" }; }
}
task Breaker { method run(): void { Counter.breakAfterWrite(); } }
function main(args: string[]): int {
    var breaker = new Breaker(); breaker.start();
    try { tick(); } catch (e: Broken) { print("failed"); }
    print(Counter.Total);
    return 0;
}
""");
        // Decision 0088 step 5c: a failed Tick rolls nothing back.
        Assert.That(output, Is.EqualTo("failed\n99\n"));
    }

    [Test]
    public void StaticWritersOfOneTypeRunOneAtATime()
    {
        var output = Run("""
class Counter {
    static field total: int = 0;
    public static property Total: int { get { return total; } }
    public static method increment(): void {
        var current = total;
        var i = 0;
        while (i < 50) { i = i + 1; }
        total = current + 1;
    }
}
class Worker { public method work(): void { Counter.increment(); } }
function main(args: string[]): int {
    var i = 0;
    while (i < 200) { var worker = new Worker(); worker.work(); i = i + 1; }
    tick();
    print(Counter.Total);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("200\n"));
    }

    [Test]
    public void SettersAndStaticMethodsCalledFromMain_WriteImmediately()
    {
        var output = Run("""
class Display {
    static field windowMode: bool = false;
    public static property WindowMode: bool { get { return windowMode; } set { windowMode = value; } }
    public static method toggle(): void { windowMode = not windowMode; }
}
function main(args: string[]): int {
    Display.WindowMode = true;
    print(Display.WindowMode);
    Display.toggle();
    print(Display.WindowMode);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("true\nfalse\n"));
    }

    [TestCase("class C { static field x: int = 0; public method m(): void { x = 1; } }", "can be used directly only in its static methods")]
    [TestCase("class C { static field x: int = 0; public method m(): void { print(x); } }", "can be used directly only in its static methods")]
    [TestCase("class C { static field x: int = 0; } class D { public static method m(): void { print(C.x); } }", "private to its type")]
    [TestCase("class C { static field x: int = 0; } function f(): void { C.x = 1; }", "private to its type")]
    [TestCase("class C { static field x: int; }", "needs an initializer")]
    [TestCase("class C { static readonly field x: int = 1; public static method m(): void { x = 2; } }", "set only by its initializer")]
    [TestCase("class C { public static field x: int = 0; }", "cannot be public")]
    [TestCase("class C { static field x: C = new C(); }", "currently support")]
    [TestCase("class C { static field x: int = 0; public static property X: int { get { return x; } } } function f(): void { C.X = 1; }", "has no setter")]
    [TestCase("class C { static field x: int = 0; static field x: int = 1; }", "already declared")]
    public void InvalidUses_AreRejected(string declarations, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            declarations + "\nfunction main(args: string[]): int { return 0; }"));
        Assert.That(error!.Message, Does.Contain(message));
    }

    [Test]
    public void TopLevelVariables_AreRejected()
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "var counter = 0;\nfunction main(args: string[]): int { return 0; }"));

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
