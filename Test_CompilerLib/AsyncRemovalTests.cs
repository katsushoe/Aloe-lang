using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

/// <summary>
/// Decision 0088 step 5b: async, the CallBuffer and the three `on error` forms are removed. Methods and Task notifications
/// run at the call site, exceptions propagate to the caller, and an exception escaping run() fails tick().
/// </summary>
public sealed class AsyncRemovalTests
{
    private const string Shop = """
exception OutOfStock { field itemId: int; }
exception Broken { }
class Shop {
    field stock: int;
    construct() { this.stock = 5; }
    public method buy(itemId: int): void {
        this.stock = this.stock - 1;
        if (itemId == 0) { throw OutOfStock { Message: "none", itemId: itemId }; }
    }
    public property Stock: int { get { return this.stock; } }
}
""";

    private const string Worker = """
task Worker {
    field count: int;
    construct() { this.count = 0; }
    method send(value: int): void { this.count = this.count + 1; if (value == 0) { var zero = 0; var bad = 1 / zero; } }
    method report(): void { print(this.count); }
    method run(): void { }
}
""";

    [TestCase("class C { construct() { } public async method f(): void { } }")]
    [TestCase("class C { async public method f(): void { } }")]
    [TestCase("class C { public static async method f(): void { } }")]
    [TestCase("trait T { public async method f(): void { } }")]
    [TestCase("interface I { async method f(): void; }")]
    public void AsyncIsACompileErrorWithGuidance(string declaration)
    {
        var error = Assert.Throws<AloeCompileException>(() => Compile(declaration));
        Assert.That(error!.Message, Does.Contain("async was removed (decision 0088)"));
    }

    [Test]
    public void AsyncStaysAReservedWord()
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "function main(args: string[]): int { var async = 1; return 0; }"));

    [TestCase("class C { on error (e: Exception) { } }", "'on error' handlers of classes and Tasks were removed")]
    [TestCase("class C { static on error (e: Exception) { } }", "'on error' handlers of classes and Tasks were removed")]
    [TestCase("task W { on error (e: Exception) { } method run(): void { } }", "'on error' handlers of classes and Tasks were removed")]
    [TestCase("function f(): void { CallBuffer.onError = null; }", "CallBuffer.onError was removed")]
    public void OnErrorFormsAreCompileErrors(string declaration, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => Compile(declaration));
        Assert.That(error!.Message, Does.Contain(message));
    }

    [Test]
    public void PublicMethodExceptionPropagatesToTheCallerWithoutRollback()
    {
        var output = Run(Shop + """
function main(args: string[]): int {
    var shop = new Shop();
    shop.buy(1);
    try { shop.buy(0); } catch (e: OutOfStock) { print(e.itemId); }
    print(shop.Stock);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("0\n3\n"));
    }

    [Test]
    public void TaskNotificationRunsAtTheCallSiteAndItsExceptionReachesTheCaller()
    {
        var output = Run(Worker + """
function main(args: string[]): int {
    var w = new Worker();
    w.send(1); w.report();
    try { w.send(0); } catch (ZeroDivisionException) { print("caught"); }
    w.report();
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("1\ncaught\n2\n"));
    }

    [Test]
    public void ExceptionFromRunFailsTheTickAndTheVmStaysUsable()
    {
        var output = Run(Shop + """
task Ticker {
    field n: int;
    construct() { this.n = 0; }
    method run(): void { this.n = this.n + 1; print(this.n); if (this.n == 2) { throw Broken { Message: "boom" }; } }
}
function main(args: string[]): int {
    var t = new Ticker();
    t.start();
    tick();
    try { tick(); } catch (e: Broken) { print(e.Message); }
    t.stop();
    tick();
    print("ok");
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("1\n2\nboom\nok\n"));
    }

    [Test]
    public void ExceptionValueIsAndAsFollowTheExceptionHierarchy()
    {
        var output = Run("""
exception AppError { field code: int; }
exception NotFound : AppError { field key: string; }
function main(args: string[]): int {
    try { throw NotFound { Message: "m", code: 4, key: "k" }; }
    catch (e: AppError) {
        print(e is NotFound); print(e is AppError); print(e is ArgumentException); print(e is Exception);
        let found: NotFound = e as NotFound;
        print(found.key);
    }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("true\ntrue\nfalse\ntrue\nk\n"));
    }

    [Test]
    public void ExceptionInfoCannotBeCastToADeclaredException()
    {
        var error = Assert.Throws<AloeCompileException>(() => Compile(
            "exception AloeError { }\nfunction f(): void { try { } catch (e: Exception) { let i: AloeError = e as AloeError; } }"));
        Assert.That(error!.Message, Does.Contain("ExceptionInfo carries only"));
    }

    private static Module Compile(string declarations)
        => new AloeCompiler().Compile(declarations + "\nfunction main(args: string[]): int { return 0; }");

    private static string Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder(); vm.OutputWriter = line => output.AppendLine(line);
        vm.RunFromEntryPoint(); Assert.That(vm.ValueStack.Count, Is.EqualTo(1)); Assert.That(vm.Pop().AsInt, Is.Zero);
        return output.ToString().Replace("\r\n", "\n");
    }
}
