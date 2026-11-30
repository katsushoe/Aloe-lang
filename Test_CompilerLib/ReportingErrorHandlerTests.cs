using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.Repl;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0066: set_error_handler as a reporting-only final handler.
public sealed class ReportingErrorHandlerTests
{
    private const string Prelude = """
import aloe.log.LogLevel;
exception OutOfStock { field itemId: int; }
function report(level: LogLevel, message: string, ex: ExceptionInfo): void {
    print(ex.TypeName); print(message); print(ex.Message);
    print(level == LogLevel.Fatal);
}
""";

    [Test]
    public void ExceptionLeavingMain_IsReportedAsFatalAndStillTerminates()
    {
        var (error, output) = RunFailing(Prelude + """
function main(args: string[]): int {
    set_error_handler(report, LogLevel.Error | LogLevel.Fatal);
    throw OutOfStock { Message: "none", itemId: 3 };
}
""");
        Assert.That(output, Is.EqualTo("OutOfStock\nOutOfStock: none\nnone\ntrue\n"));
        Assert.That(error, Is.InstanceOf<AloeThrownException>());
    }

    [Test]
    public void TickFailureLeavingMain_IsReported()
    {
        var (_, output) = RunFailing(Prelude + """
class Shop { public async method buy(itemId: int): void { throw OutOfStock { Message: "sold out", itemId: itemId }; } }
function main(args: string[]): int {
    set_error_handler(report);
    var shop = new Shop();
    shop.buy(1);
    tick();
    return 0;
}
""");
        Assert.That(output, Does.StartWith("OutOfStock\n").And.Contain("sold out\n").And.EndWith("true\n"));
    }

    [Test]
    public void BuiltinRuntimeError_IsReportedWithItsTypeName()
    {
        var (_, output) = RunFailing(Prelude + """
function main(args: string[]): int {
    set_error_handler(report);
    var zero = 0;
    print(1 / zero);
    return 0;
}
""");
        Assert.That(output, Does.StartWith("ZeroDivisionException\n").And.EndWith("true\n"));
    }

    [Test]
    public void VmErrorFromChangingTheHandlerDuringTick_IsReported()
    {
        var (error, output) = RunFailing(Prelude + """
function changer(): void { clear_error_handler(); }
class Worker { public async method work(): void { changer(); } }
function main(args: string[]): int {
    set_error_handler(report);
    var worker = new Worker();
    worker.work();
    tick();
    return 0;
}
""");
        Assert.That(error, Is.InstanceOf<VmException>());
        Assert.That(output, Does.StartWith("VmException\n"));
    }

    [Test]
    public void LevelsWithoutFatal_DoNotCallTheHandler()
    {
        var (_, output) = RunFailing(Prelude + """
function main(args: string[]): int {
    set_error_handler(report, LogLevel.Error | LogLevel.Warn);
    throw OutOfStock { Message: "none", itemId: 3 };
}
""");
        Assert.That(output, Is.Empty);
    }

    [Test]
    public void ClearErrorHandler_RestoresTheDefaultBehavior()
    {
        var (_, output) = RunFailing(Prelude + """
function main(args: string[]): int {
    set_error_handler(report);
    clear_error_handler();
    throw OutOfStock { Message: "none", itemId: 3 };
}
""");
        Assert.That(output, Is.Empty);
    }

    [Test]
    public void LastRegistrationWins()
    {
        var (_, output) = RunFailing(Prelude + """
function other(level: LogLevel, message: string, ex: ExceptionInfo): void { print("other"); print(ex.Message); }
function main(args: string[]): int {
    set_error_handler(report);
    set_error_handler(other, LogLevel.All);
    throw OutOfStock { Message: "none", itemId: 3 };
}
""");
        Assert.That(output, Is.EqualTo("other\nnone\n"));
    }

    [Test]
    public void HandledExceptionsAndNormalEnd_DoNotCallTheHandler()
    {
        var output = Run(Prelude + """
class Shop {
    public async method buy(itemId: int): void { throw OutOfStock { Message: "sold out", itemId: itemId }; }
    on error (e: OutOfStock) { print("class handler"); }
}
class Failing { public async method fail(): void { throw OutOfStock { Message: "x", itemId: 0 }; } }
function main(args: string[]): int {
    set_error_handler(report);
    try { throw OutOfStock { Message: "caught", itemId: 1 }; } catch (e: OutOfStock) { print("catch"); }
    var shop = new Shop(); shop.buy(1); tick();
    var failing = new Failing(); failing.fail();
    try { tick(); } catch (e: OutOfStock) { print("tick caught"); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("catch\nclass handler\ntick caught\n"));
    }

    [Test]
    public void ExceptionInsideTheHandler_IsIgnoredWithoutRecursion()
    {
        var (error, output) = RunFailing(Prelude + """
function broken(level: LogLevel, message: string, ex: ExceptionInfo): void {
    print("handler");
    throw OutOfStock { Message: "inner", itemId: 9 };
}
function main(args: string[]): int {
    set_error_handler(broken);
    throw OutOfStock { Message: "outer", itemId: 3 };
}
""");
        Assert.That(output, Is.EqualTo("handler\n"));
        Assert.That(error.Message, Does.Contain("outer"));
    }

    [Test]
    public void FullyQualifiedNamesAndAliasedLogLevel_AreAccepted()
    {
        var (_, output) = RunFailing("""
import aloe.log.LogLevel as Level;
function report(level: Level, message: string, ex: ExceptionInfo): void { print(level == aloe.log.LogLevel.Fatal); }
function main(args: string[]): int {
    aloe.system.set_error_handler(report, Level.Fatal);
    var zero = 0;
    print(1 / zero);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("true\n"));
    }

    [TestCase("function bad(level: LogLevel, message: string): void { }\nfunction f(): void { set_error_handler(bad); }",
        "free function (level: LogLevel, message: string, ex: ExceptionInfo): void")]
    [TestCase("function f(): void { set_error_handler(missing); }", "free function (level: LogLevel")]
    [TestCase("class C { public async method m(): void { set_error_handler(report); } }", "only from main or free functions")]
    [TestCase("class C { private method m(): void { clear_error_handler(); } }", "only from main or free functions")]
    [TestCase("function f(): void { set_error_handler(report, 3); }", "must be an aloe.log.LogLevel value")]
    [TestCase("function f(): void { clear_error_handler(1); }", "does not accept arguments")]
    public void InvalidUses_AreRejected(string declarations, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            Prelude + declarations + "\nfunction main(args: string[]): int { return 0; }"));
        Assert.That(error!.Message, Does.Contain(message));
    }

    [Test]
    public void TaskCode_CannotSetTheHandler()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Prelude + """
task Worker {
    construct() { }
    method run(): void { clear_error_handler(); }
}
function main(args: string[]): int { return 0; }
"""));
        Assert.That(error!.Message, Does.Contain("only from main or free functions"));
    }

    [Test]
    public void HandlerSignatureNeedsTheLogLevelImport()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile("""
function report(level: LogLevel, message: string, ex: ExceptionInfo): void { }
function main(args: string[]): int { set_error_handler(report); return 0; }
"""));
        Assert.That(error!.Message, Does.Contain("import aloe.log.LogLevel"));
    }

    [Test]
    public void Repl_CallsTheHandlerButKeepsRunning()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("import aloe.log.LogLevel;").Success, Is.True);
        var declare = repl.Submit("function report(level: LogLevel, message: string, ex: ExceptionInfo): void { print(ex.TypeName); }");
        Assert.That(declare.Success, Is.True, declare.Error);
        var set = repl.Submit("set_error_handler(report);");
        Assert.That(set.Success, Is.True, set.Error);

        var failed = repl.Submit("var zero = 0; print(1 / zero);");
        Assert.That(failed.Success, Is.False);
        Assert.That(failed.Output, Does.Contain("ZeroDivisionException"));
        Assert.That(failed.ExitRequested, Is.False);
        Assert.That(repl.Submit(":reset").Success, Is.True);
        var next = repl.Submit("print(2);");
        Assert.That(next.Success, Is.True, next.Error);
        Assert.That(next.Output, Does.EndWith("2\n"));
    }

    private static string Run(string source)
    {
        var vm = CreateVm(source, out var output);
        vm.RunFromEntryPoint();
        return output.ToString().Replace("\r\n", "\n");
    }

    private static (Exception Error, string Output) RunFailing(string source)
    {
        var vm = CreateVm(source, out var output);
        var error = Assert.Catch<Exception>(() => vm.RunFromEntryPoint())!;
        return (error, output.ToString().Replace("\r\n", "\n"));
    }

    private static AloeVm CreateVm(string source, out StringBuilder output)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var buffer = new StringBuilder(); vm.OutputWriter = line => buffer.AppendLine(line);
        output = buffer;
        return vm;
    }
}
