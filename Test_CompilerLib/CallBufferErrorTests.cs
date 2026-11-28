using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0065: class `on error`, CallBuffer.onError and whole-Tick failure.
public sealed class CallBufferErrorTests
{
    private const string Shop = """
exception OutOfStock { field itemId: int; }
exception Broken { }
class Shop {
    field stock: int;
    field misses: int;
    construct() { this.stock = 5; this.misses = 0; }
    public async method buy(itemId: int): void {
        this.stock = this.stock - 1;
        if (itemId == 0) { throw OutOfStock { Message: "none", itemId: itemId }; }
    }
    public property Stock: int { get { return this.stock; } }
    public property Misses: int { get { return this.misses; } }
}
""";

    [Test]
    public void DefaultFailure_RollsBackDiscardsCallsAndLeavesVmUsable()
    {
        var result = Run(Shop + """
function main(args: string[]): int {
    var shop = new Shop();
    shop.buy(1); shop.buy(0); shop.buy(2);
    try { tick(); } catch (e: OutOfStock) { print(e.itemId); }
    print(shop.Stock);
    shop.buy(3); tick();
    print(shop.Stock);
    return 0;
}
""");
        Assert.That(result.Output, Is.EqualTo("0\n5\n4\n"));
    }

    [Test]
    public void ClassHandler_HandlesKeepsPartialChangesAndContinuesTick()
    {
        var result = Run(Shop.Replace("    public property Stock", """
    on error (e: OutOfStock, call: CallInfo) { this.misses = this.misses + 1; print(call.Kind); print(call.TypeName); print(call.MethodName); print(e.itemId); }
    public property Stock
""") + """
function main(args: string[]): int {
    var shop = new Shop();
    shop.buy(0); shop.buy(1);
    tick();
    print(shop.Stock); print(shop.Misses);
    return 0;
}
""");
        Assert.That(result.Output, Is.EqualTo("instance\nShop\nbuy\n0\n3\n1\n"));
    }

    [Test]
    public void ClassHandlersMatchInSourceOrderAndDerivedBeforeBase()
    {
        var result = Run("""
exception AppError { }
exception NotFound : AppError { }
class Base {
    public async method fail(): void { throw NotFound { Message: "m" }; }
    on error (e: AppError) { print("base"); }
}
class Derived extends Base {
    on error (e: Broken) { print("broken"); }
    on error (e: NotFound) { print("derived first"); }
    on error (e: Exception) { print("derived second"); }
}
exception Broken { }
function main(args: string[]): int { var d = new Derived(); var b = new Base(); d.fail(); tick(); b.fail(); tick(); return 0; }
""".Replace("exception Broken { }\nfunction", "function").Replace("exception NotFound : AppError { }", "exception NotFound : AppError { }\nexception Broken { }"));
        Assert.That(result.Output, Is.EqualTo("derived first\nbase\n"));
    }

    [Test]
    public void Escalation_ClassRethrowThenCallBufferHandlerHandles()
    {
        var result = Run(Shop.Replace("    public property Stock", """
    on error (e: OutOfStock) { print("class"); throw; }
    public property Stock
""") + """
function onAsync(e: Exception, call: CallInfo): void {
    print(call.Kind);
    if (e is OutOfStock) { let stock: OutOfStock = e as OutOfStock; print(stock.itemId); } else { throw; }
}
function main(args: string[]): int {
    CallBuffer.onError = onAsync;
    var shop = new Shop();
    shop.buy(0); shop.buy(1);
    tick();
    print(shop.Stock);
    return 0;
}
""");
        Assert.That(result.Output, Is.EqualTo("class\ninstance\n0\n3\n"));
    }

    [Test]
    public void Escalation_NewExceptionFromClassHandlerReachesCallBufferHandler()
    {
        var result = Run(Shop.Replace("    public property Stock", """
    on error (e: OutOfStock) { throw Broken { Message: "replaced" }; }
    public property Stock
""") + """
function onAsync(e: Exception, call: CallInfo): void { print(e.TypeName); print(e.Message); }
function main(args: string[]): int { CallBuffer.onError = onAsync; var shop = new Shop(); shop.buy(0); tick(); return 0; }
""");
        Assert.That(result.Output, Is.EqualTo("Broken\nreplaced\n"));
    }

    [Test]
    public void Escalation_CallBufferHandlerRethrowFailsTickAndNullRestoresDefault()
    {
        var result = Run(Shop + """
function rethrowAll(e: Exception, call: CallInfo): void { print("global"); throw; }
function main(args: string[]): int {
    var shop = new Shop();
    CallBuffer.onError = rethrowAll;
    shop.buy(0);
    try { tick(); } catch (e: OutOfStock) { print("failed"); }
    CallBuffer.onError = null;
    shop.buy(0);
    try { tick(); } catch (e: Exception) { print(e.TypeName); }
    print(shop.Stock);
    return 0;
}
""");
        Assert.That(result.Output, Is.EqualTo("global\nfailed\nOutOfStock\n5\n"));
    }

    [Test]
    public void Escalation_NewExceptionInCallBufferHandlerFailsTickWithThatException()
    {
        var result = Run(Shop + """
function replaceAll(e: Exception, call: CallInfo): void { throw Broken { Message: "from handler" }; }
function main(args: string[]): int {
    var shop = new Shop();
    CallBuffer.onError = replaceAll;
    shop.buy(0);
    try { tick(); } catch (e: Broken) { print(e.Message); }
    print(shop.Stock);
    return 0;
}
""");
        Assert.That(result.Output, Is.EqualTo("from handler\n5\n"));
    }

    [Test]
    public void ParallelFailures_CallBufferHandlerCallsAreSerialized()
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(Shop + """
function onAsync(e: Exception, call: CallInfo): void { print("enter"); print("leave"); }
function main(args: string[]): int {
    CallBuffer.onError = onAsync;
    var a = new Shop(); var b = new Shop(); var c = new Shop(); var d = new Shop();
    a.buy(0); b.buy(0); c.buy(0); d.buy(0);
    tick();
    return 0;
}
""")));
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings) { MaxVmThreads = 4 };
        var gate = new object();
        var output = new List<string>();
        vm.OutputWriter = line => { Thread.Sleep(20); lock (gate) output.Add(line); };
        vm.RunFromEntryPoint();
        Assert.That(output, Has.Count.EqualTo(8));
        for (var i = 0; i < output.Count; i += 2)
            Assert.That(output.Skip(i).Take(2), Is.EqualTo(new[] { "enter", "leave" }), "CallBuffer.onError calls must not overlap.");
    }

    [Test]
    public void StaticHandlerAndCallInfoForStaticCalls()
    {
        var result = Run("""
exception Bad { }
class Registry {
    public static async method register(): void { throw Bad { Message: "b" }; }
    static on error (e: Bad, call: CallInfo) { print(call.Kind); print(call.TypeName); print(call.MethodName); }
}
function main(args: string[]): int { Registry.register(); tick(); return 0; }
""");
        Assert.That(result.Output, Is.EqualTo("static\nRegistry\nregister\n"));
    }

    [Test]
    public void HandlerMayEnqueueAsyncCallsProcessedInTheSameTick()
    {
        var result = Run(Shop + """
class Log { public static async method note(): void { print("noted"); } }
function onAsync(e: Exception, call: CallInfo): void { Log.note(); }
function main(args: string[]): int { CallBuffer.onError = onAsync; var shop = new Shop(); shop.buy(0); tick(); print("after"); return 0; }
""");
        Assert.That(result.Output, Is.EqualTo("noted\nafter\n"));
    }

    [Test]
    public void AsyncBodiesMayUseTryCatch()
    {
        var result = Run(Shop.Replace("    public property Stock", """
    public async method safeBuy(itemId: int): void { try { throw OutOfStock { Message: "x", itemId: itemId }; } catch (e: OutOfStock) { print(e.itemId); } }
    public property Stock
""") + """
function main(args: string[]): int { var shop = new Shop(); shop.safeBuy(7); tick(); return 0; }
""");
        Assert.That(result.Output, Is.EqualTo("7\n"));
    }

    [Test]
    public void MultipleFailuresInOneTickAreCountedInTheReportedMessage()
    {
        var result = Run(Shop + """
function main(args: string[]): int {
    var first = new Shop(); var second = new Shop();
    first.buy(0); second.buy(0);
    try { tick(); } catch (e: OutOfStock) { print(e.Message); }
    return 0;
}
""");
        Assert.That(result.Output, Does.StartWith("none (2 failures in this Tick"));
    }

    [Test]
    public void ExceptionValueIsAndAsFollowTheExceptionHierarchy()
    {
        var result = Run("""
exception AppError { field code: int; }
exception NotFound : AppError { field key: string; }
function check(e: Exception, call: CallInfo): void { }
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
        Assert.That(result.Output, Is.EqualTo("true\ntrue\nfalse\ntrue\nk\n"));
    }

    private const string Worker = """
task Worker {
    field count: int;
    construct() { this.count = 0; }
    method send(value: int): void { this.count = this.count + 1; if (value == 0) { var zero = 0; var bad = 1 / zero; } }
    method report(): void { print(this.count); }
    method run(): void { }
}
""";

    [Test]
    public void TaskNotificationFailureReachesCallBufferHandlerWithTaskCallInfo()
    {
        var result = Run(Worker + """
function onAsync(e: Exception, call: CallInfo): void { print(call.Kind); print(call.TypeName); print(call.MethodName); print(e.TypeName); }
function main(args: string[]): int { CallBuffer.onError = onAsync; var w = new Worker(); w.send(0); tick(); w.report(); tick(); return 0; }
""");
        Assert.That(result.Output, Is.EqualTo("task\nWorker\nsend\nZeroDivisionException\n1\n"));
    }

    [Test]
    public void TaskFieldsAreRolledBackWhenTheTickFails()
    {
        var result = Run(Worker + """
function main(args: string[]): int {
    var w = new Worker();
    w.send(1); w.send(0);
    try { tick(); } catch (ZeroDivisionException) { print("failed"); }
    w.report(); tick();
    return 0;
}
""");
        Assert.That(result.Output, Is.EqualTo("failed\n0\n"));
    }

    private static string WorkerWith(string handlers)
        => Worker.Replace("    method run(): void { }", handlers + "\n    method run(): void { }");

    [Test]
    public void TaskHandler_HandlesInTaskContextAndKeepsTaskChanges()
    {
        var result = Run(WorkerWith("""
    field misses: int;
    on error (e: ZeroDivisionException, call: CallInfo) { this.misses = this.misses + 1; print(call.Kind); print(call.TypeName); print(call.MethodName); print(e.TypeName); }
    method showMisses(): void { print(this.misses); }
""").Replace("construct() { this.count = 0; }", "construct() { this.count = 0; this.misses = 0; }") + """
function main(args: string[]): int { var w = new Worker(); w.send(0); w.send(1); tick(); w.report(); w.showMisses(); tick(); return 0; }
""");
        Assert.That(result.Output, Is.EqualTo("task\nWorker\nsend\nZeroDivisionException\n2\n1\n"));
    }

    [Test]
    public void TaskHandlers_MatchInSourceOrderAndSkipNonMatchingTypes()
    {
        var result = Run("exception Other { }\n" + WorkerWith("""
    on error (e: Other) { print("other"); }
    on error (e: SystemException) { print("system"); }
    on error (e: Exception) { print("any"); }
""") + """
function main(args: string[]): int { var w = new Worker(); w.send(0); tick(); return 0; }
""");
        Assert.That(result.Output, Is.EqualTo("system\n"));
    }

    [Test]
    public void TaskHandler_RethrowEscalatesToCallBufferHandler()
    {
        var result = Run(WorkerWith("""
    on error (e: Exception) { print("task"); throw; }
""") + """
function onAsync(e: Exception, call: CallInfo): void { print("global"); print(e.TypeName); }
function main(args: string[]): int { CallBuffer.onError = onAsync; var w = new Worker(); w.send(0); tick(); return 0; }
""");
        Assert.That(result.Output, Is.EqualTo("task\nglobal\nZeroDivisionException\n"));
    }

    [Test]
    public void TaskHandler_NewExceptionWithoutGlobalHandlerFailsTheTickAndRollsBack()
    {
        var result = Run("exception Replaced { }\n" + WorkerWith("""
    on error (e: Exception) { this.count = 100; throw Replaced { Message: "replaced" }; }
""") + """
function main(args: string[]): int {
    var w = new Worker();
    w.send(0);
    try { tick(); } catch (e: Replaced) { print(e.Message); }
    w.report(); tick();
    return 0;
}
""");
        Assert.That(result.Output, Is.EqualTo("replaced\n0\n"));
    }

    [Test]
    public void TaskHandler_RejectsNonExceptionTypeAndBadCallInfoParameter()
    {
        Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(WorkerWith("    on error (e: int) { }") +
            "function main(args: string[]): int { return 0; }"));
        Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(WorkerWith("    on error (e: Exception, call: int) { }") +
            "function main(args: string[]): int { return 0; }"));
        var inTask = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            Worker.Replace("method report(): void { print(this.count); }", "method report(): void { CallBuffer.onError = null; }") +
            "function main(args: string[]): int { return 0; }"));
        Assert.That(inTask!.Message, Does.Contain("only from main or free functions"));
    }

    [Test]
    public void SettingOnErrorDuringTickFailsTheTick()
    {
        var result = Run(Shop + """
function setter(): void { CallBuffer.onError = null; }
class Changer { public async method change(): void { setter(); } }
function main(args: string[]): int {
    var changer = new Changer(); changer.change();
    try { tick(); } catch (e: VmException) { print("vm"); }
    return 0;
}
""");
        Assert.That(result.Output, Is.EqualTo("vm\n"));
    }

    [TestCase("class C { public async method m(): void { CallBuffer.onError = null; } }", "only from main or free functions")]
    [TestCase("function bad(e: Exception): void { } function f(): void { CallBuffer.onError = bad; }", "free function (e: Exception, call: CallInfo): void")]
    [TestCase("function f(): void { CallBuffer.onError = missing; }", "free function (e: Exception, call: CallInfo): void")]
    [TestCase("function f(): void { CallBuffer.other = null; }", "only the onError property")]
    [TestCase("class C { on error (e: int) { } }", "handles an exception type")]
    [TestCase("class C { on error (e: Exception, call: string) { } }", "must be typed CallInfo")]
    [TestCase("class C { public on error (e: Exception) { } }", "accepts only the static modifier")]
    [TestCase("function f(): void { try { } catch (e: Exception) { let i: AloeError = e as AloeError; } } exception AloeError { }", "ExceptionInfo carries only")]
    public void InvalidHandlerUses_AreRejected(string declarations, string message)
    {
        var source = declarations.Contains("exception AloeError", StringComparison.Ordinal)
            ? "exception AloeError { }\n" + declarations.Replace(" exception AloeError { }", "") : declarations;
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            Shop + source + "\nfunction main(args: string[]): int { return 0; }"));
        Assert.That(error!.Message, Does.Contain(message));
    }

    private static (long ExitCode, string Output) Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder(); vm.OutputWriter = line => output.AppendLine(line);
        vm.RunFromEntryPoint(); Assert.That(vm.ValueStack.Count, Is.EqualTo(1));
        return (vm.Pop().AsInt, output.ToString().Replace("\r\n", "\n"));
    }
}
