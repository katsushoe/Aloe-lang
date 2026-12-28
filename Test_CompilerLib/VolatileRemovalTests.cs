using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0088 step 5c: Volatile State, Committed State and Tick Commit are removed.
public sealed class VolatileRemovalTests
{
    [Test]
    public void PropertyReadDuringTick_SeesTheLatestFieldWrite()
    {
        var output = Run("""
class Counter {
    field n: int;
    construct() { this.n = 1; }
    public property N: int { get { return this.n; } }
    public method set(value: int): void { this.n = value; }
}
class Reader {
    public method show(c: Counter): void { print(c.N); }
}
task Worker {
    field c: Counter;
    field r: Reader;
    construct(c: Counter, r: Reader) { this.c = c; this.r = r; }
    method run(): void { var c = this.c; c.set(7); var r = this.r; r.show(c); }
}
function main(args: string[]): int {
    var c = new Counter();
    var w = new Worker(c, new Reader());
    w.start();
    tick();
    print(c.N);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("7\n7\n"));
    }

    [Test]
    public void FailedTick_KeepsFieldAndListWrites()
    {
        var output = Run("""
exception Broken { }
class Store {
    field n: int;
    field xs: int();
    construct() { this.n = 1; this.xs = (1,); }
    public property N: int { get { return this.n; } }
    public property First: int { get { return this.xs[0]; } }
    public method breakAfterWrite(): void { this.n = 5; this.xs[0] = 2; throw Broken { Message: "x" }; }
}
task Breaker {
    field s: Store;
    construct(s: Store) { this.s = s; }
    method run(): void { var s = this.s; s.breakAfterWrite(); }
}
function main(args: string[]): int {
    var s = new Store();
    var b = new Breaker(s);
    b.start();
    try { tick(); } catch (e: Broken) { print("failed"); }
    print(s.N);
    print(s.First);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("failed\n5\n2\n"));
    }

    [Test]
    public void GettersWriteLikeMethods()
        => Assert.That(Run("function consume(values: Integer[]): int { let n: int = unbox values[0]; return n; }\nclass Store { field values: Integer[]; construct() { this.values = [42]; } public property Value: int { get { return consume(this.values); } } }\nfunction main(args: string[]): int { print(new Store().Value); return 0; }"), Is.EqualTo("42\n"));

    private static string Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder();
        vm.OutputWriter = line => output.AppendLine(line);
        vm.RunFromEntryPoint();
        return output.ToString().Replace("\r\n", "\n");
    }
}
