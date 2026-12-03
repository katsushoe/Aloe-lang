using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.Repl;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0076: aloe.system.exit() / exit(code) and process exit codes.
public sealed class ProcessExitTests
{
    private const string Main = "function main(args: string[]): int {\n";

    [Test]
    public void ExitWithoutArgument_EndsWithZeroAndSkipsLaterStatements()
    {
        var (vm, output) = Run(Main + "    print(\"before\");\n    exit();\n    print(\"after\");\n    return 5;\n}\n");
        Assert.That(output, Is.EqualTo("before\n"));
        Assert.That(vm.ExitCode, Is.EqualTo(0));
        Assert.That(vm.ProcessExitCode, Is.EqualTo(0));
    }

    [TestCase("3", 3)]
    [TestCase("-1", -1)]
    [TestCase("1000", 1000)]
    [TestCase("2147483647", int.MaxValue)]
    [TestCase("ALOE_INT_MIN", int.MinValue)]
    [TestCase("1 + 1", 2)]
    public void ExitCode_IsPassedThroughUnchanged(string code, int expected)
    {
        var (vm, _) = Run(Main + $"    exit({code});\n    return 0;\n}}\n");
        Assert.That(vm.ExitCode, Is.EqualTo(expected));
        Assert.That(vm.ProcessExitCode, Is.EqualTo(expected));
    }

    [Test]
    public void WithoutExit_TheProcessExitCodeIsMainsReturnValue()
    {
        var (vm, _) = Run(Main + "    return 7;\n}\n");
        Assert.That(vm.ExitCode, Is.Null);
        Assert.That(vm.ProcessExitCode, Is.EqualTo(7));
    }

    [Test]
    public void ExitFromNestedFunctions_SkipsCatchAndFinally()
    {
        var (vm, output) = Run("""
function inner(code: int): int { exit(code); return 1; }
function outer(): int {
    try { return inner(4); }
    catch (e: Exception) { print("catch"); }
    finally { print("inner finally"); }
    return 2;
}
function main(args: string[]): int {
    try { print(outer()); }
    catch { print("catch-all"); }
    finally { print("finally"); }
    return 0;
}
""");
        Assert.That(output, Is.Empty);
        Assert.That(vm.ProcessExitCode, Is.EqualTo(4));
    }

    [Test]
    public void PendingCallBufferEntries_AreDiscarded()
    {
        var (vm, output) = Run("""
class Worker {
    public async method work(): void { print("worked"); }
}
function main(args: string[]): int {
    var worker = new Worker();
    worker.work();
    exit(6);
    tick();
    return 0;
}
""");
        Assert.That(output, Is.Empty);
        Assert.That(vm.ProcessExitCode, Is.EqualTo(6));
    }

    private const string Echo = """
filter Echo {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { output.write(value); }
        output.close();
    }
}
""";

    [Test]
    public void WaitingFilterContexts_DoNotCauseADeadlockError()
    {
        var waiting = Echo + Main + """
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<int> = pipe<int>.create();
    source | filter(Echo) | results;
    source.write(1);
""";
        Assert.Throws<VmException>(() => Run(waiting + "    return 0;\n}\n"), "Without exit the waiting filter is a deadlock.");
        var (vm, _) = Run(waiting + "    exit(9);\n    return 0;\n}\n");
        Assert.That(vm.ProcessExitCode, Is.EqualTo(9));
    }

    [Test]
    public void ExitInsideAFilter_IsAVmError()
    {
        var error = Assert.Throws<VmException>(() => Run("""
function stop(): void { exit(1); }
filter Stopper {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { stop(); output.write(value); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<int> = pipe<int>.create();
    source | filter(Stopper) | results;
    source.write(1); source.close();
    foreach (value in results) { print(value); }
    return 0;
}
"""));
        Assert.That(error!.Message, Does.Contain("only from main and functions it calls synchronously"));
    }

    [Test]
    public void ExitDuringTick_FailsTheTick()
    {
        var (vm, output) = Run("""
function stop(): void { exit(1); }
class Worker {
    public async method work(): void { stop(); }
}
function main(args: string[]): int {
    var worker = new Worker();
    worker.work();
    try { tick(); }
    catch (e: Exception) { print("tick failed"); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("tick failed\n"));
        Assert.That(vm.ExitCode, Is.Null);
        Assert.That(vm.ProcessExitCode, Is.Zero);
    }

    [Test]
    public void ExitInsideTheErrorHandler_IsIgnoredAndTerminationContinues()
    {
        var vm = Compile("""
import aloe.log.LogLevel;
function report(level: LogLevel, message: string, ex: ExceptionInfo): void { print("handler"); exit(0); }
function main(args: string[]): int {
    set_error_handler(report);
    var zero = 0;
    print(1 / zero);
    return 0;
}
""", out var output);
        Assert.That(() => vm.RunFromEntryPoint(), Throws.Exception);
        Assert.That(output.ToString(), Is.EqualTo("handler\n"));
        Assert.That(vm.ExitCode, Is.Null);
    }

    [Test]
    public void ExitDoesNotCallTheErrorHandler()
    {
        var (vm, output) = Run("""
import aloe.log.LogLevel;
function report(level: LogLevel, message: string, ex: ExceptionInfo): void { print("handler"); }
function main(args: string[]): int {
    set_error_handler(report);
    exit(2);
    return 0;
}
""");
        Assert.That(output, Is.Empty);
        Assert.That(vm.ProcessExitCode, Is.EqualTo(2));
    }

    [Test]
    public void TaskAndClassCode_CannotCallExit()
    {
        var task = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile("""
task Worker {
    construct() { }
    method run(): void { exit(1); }
}
function main(args: string[]): int { return 0; }
"""));
        Assert.That(task!.Message, Does.Contain("only from main or free functions"));
        var type = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile("""
class Worker {
    public async method work(): void { exit(1); }
}
function main(args: string[]): int { return 0; }
"""));
        Assert.That(type!.Message, Does.Contain("only from main or free functions"));
    }

    [TestCase("exit(\"x\");", "code argument of exit must be an int")]
    [TestCase("exit(1.5);", "code argument of exit must be an int")]
    [TestCase("exit(1, 2);", "exit takes () or (code: int)")]
    [TestCase("var x = exit(1);", "")]
    public void InvalidCalls_AreRejected(string statement, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Main + "    " + statement + "\n    return 0;\n}\n"));
        Assert.That(error!.Message, Does.Contain(message));
    }

    [Test]
    public void FullyQualifiedName_Works()
    {
        var (vm, _) = Run(Main + "    aloe.system.exit(8);\n    return 0;\n}\n");
        Assert.That(vm.ProcessExitCode, Is.EqualTo(8));
    }

    [Test]
    public void UserFunctionNamedExit_TakesPrecedence()
    {
        var (vm, output) = Run("""
function exit(code: int): void { print(code); }
function main(args: string[]): int {
    exit(3);
    return 1;
}
""");
        Assert.That(output, Is.EqualTo("3\n"));
        Assert.That(vm.ExitCode, Is.Null);
        Assert.That(vm.ProcessExitCode, Is.EqualTo(1));
    }

    [Test]
    public void FullyQualifiedExit_HiddenByAUserExit_IsACompileError()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile("""
function exit(code: int): void { print(code); }
function main(args: string[]): int {
    aloe.system.exit(3);
    return 0;
}
"""));
        Assert.That(error!.Message, Does.Contain("is hidden by a declaration of 'exit'"));
    }

    [Test]
    public void DirectWasm_RejectsExit()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().CompileForWasm(Main + "    exit(1);\n    return 0;\n}\n"));
        Assert.That(error!.Message, Does.Contain("exit() is unsupported by direct WASM"));
    }

    [Test]
    public void TheSameVm_RunsAgainAfterExit()
    {
        var vm = Compile(Main + "    print(\"run\");\n    exit(5);\n    return 0;\n}\n", out var output);
        vm.RunFromEntryPoint();
        vm.RunFromEntryPoint();
        Assert.That(output.ToString(), Is.EqualTo("run\nrun\n"));
        Assert.That(vm.ExitCode, Is.EqualTo(5));
        Assert.That(vm.ValueStack, Is.Empty);
    }

    [Test]
    public void Repl_ReportsTheCodeAndResetsTheSession()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("var x = 10;").Success, Is.True);
        var exited = repl.Submit("exit(4);");
        Assert.That(exited.Success, Is.True, exited.Error);
        Assert.That(exited.ExitRequested, Is.False, "The REPL itself keeps running.");
        Assert.That(exited.Output, Is.EqualTo("exit code 4\nSession reset.\n"));
        var after = repl.Submit("x");
        Assert.That(after.Success, Is.False, "x was discarded with the session.");
        Assert.That(repl.Submit("var y = 2;").Success, Is.True);
        Assert.That(repl.Submit("y").Output, Is.EqualTo("2\n"));
    }

    [Test]
    public void Repl_StandaloneProgramReportsTheCode()
    {
        var repl = new AloeReplSession();
        var result = repl.Submit(Main + "    print(\"run\");\n    exit(3);\n    return 0;\n}\n");
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Output, Is.EqualTo("run\nexit code 3\n"));
    }

    private static AloeVm Compile(string source, out StringBuilder output)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var buffer = new StringBuilder();
        vm.OutputWriter = line => buffer.Append(line).Append('\n');
        output = buffer;
        return vm;
    }

    private static (AloeVm Vm, string Output) Run(string source)
    {
        var vm = Compile(source, out var output);
        vm.RunFromEntryPoint();
        return (vm, output.ToString());
    }
}
