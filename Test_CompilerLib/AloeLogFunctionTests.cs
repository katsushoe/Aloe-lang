using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0074: aloe.log.log / log_ex write through the VM logger.
public sealed class AloeLogFunctionTests
{
    private const string Main = "function main(args: string[]): int {\n";

    [Test]
    public void EachLevel_IsWrittenWithItsName()
    {
        var (log, output) = Run("import aloe.log.*;\n" + Main + """
    log(LogLevel.Fatal, "f");
    log(LogLevel.Error, "e");
    log(LogLevel.Warn, "w");
    log(LogLevel.Info, "i");
    log(LogLevel.Debug, "d");
    print("done");
    return 0;
}
""");
        Assert.That(log, Is.EqualTo("[FATAL] f\n[ERROR] e\n[WARNING] w\n[INFO] i\n[DEBUG] d\n"));
        Assert.That(output, Is.EqualTo("done\n"));
    }

    [Test]
    public void LogEx_AppendsTheExceptionTypeAndMessage()
    {
        var (log, _) = Run("import aloe.log.*;\nexception SaveFailed { field code: int; }\n" + Main + """
    try { throw SaveFailed { Message: "denied", code: 5 }; }
    catch (e: SaveFailed) { log_ex(LogLevel.Error, "save failed", e); }
    try { var zero = 0; print(1 / zero); }
    catch (e: Exception) { log_ex(LogLevel.Warn, "math", e); }
    return 0;
}
""");
        Assert.That(log, Does.StartWith("[ERROR] save failed (SaveFailed: denied)\n[WARNING] math (ZeroDivisionException: "));
    }

    [Test]
    public void MinimumLevel_FiltersAndTraceIsOffByDefault()
    {
        var source = "import aloe.log.*;\n" + Main +
                     "    log(LogLevel.Trace, \"t\"); log(LogLevel.Debug, \"d\"); log(LogLevel.Error, \"e\");\n    return 0;\n}\n";
        Assert.That(Run(source).Log, Is.EqualTo("[DEBUG] d\n[ERROR] e\n"));
        Assert.That(Run(source, settings => settings.MinimumLevel = AloeLogLevel.Trace).Log, Is.EqualTo("[TRACE] t\n[DEBUG] d\n[ERROR] e\n"));
        Assert.That(Run(source, settings => settings.MinimumLevel = AloeLogLevel.Error).Log, Is.EqualTo("[ERROR] e\n"));
        Assert.That(Run(source, settings => settings.Enabled = false).Log, Is.Empty);
    }

    [TestCase("LogLevel.All")]
    [TestCase("LogLevel.None")]
    [TestCase("LogLevel.Error | LogLevel.Warn")]
    public void LevelWithoutExactlyOneBit_IsAVmError(string level)
    {
        var error = Assert.Throws<VmException>(() => Run("import aloe.log.*;\n" + Main + $"    log({level}, \"x\");\n    return 0;\n}}\n"));
        Assert.That(error!.Message, Does.Contain("exactly one LogLevel"));
    }

    [Test]
    public void AliasesAndFullyQualifiedNamesWork()
    {
        var (log, _) = Run("import aloe.log.log as write;\nimport aloe.log.LogLevel as Level;\n" + Main + """
    write(Level.Info, "alias");
    aloe.log.log_ex(aloe.log.LogLevel.Warn, "fq", ExceptionInfo { Message: "m", TypeName: "T" });
    return 0;
}
""");
        Assert.That(log, Is.EqualTo("[INFO] alias\n[WARNING] fq (T: m)\n"));
    }

    [Test]
    public void UserFunctionNamedLog_TakesPrecedence()
    {
        var (log, output) = Run("""
import aloe.log.*;
function log(value: int): void { print(value); }
function main(args: string[]): int {
    log(7);
    aloe.log.log(LogLevel.Info, "standard");
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("7\n"));
        Assert.That(log, Is.EqualTo("[INFO] standard\n"));
    }

    [Test]
    public void ObjectCodeDuringTickMayLog_AndTheErrorHandlerIsNotCalled()
    {
        var (log, output) = Run("""
import aloe.log.*;
function report(level: LogLevel, message: string, ex: ExceptionInfo): void { print("handler"); }
class Worker {
    public async method work(): void { log(LogLevel.Warn, "from tick"); }
}
function main(args: string[]): int {
    set_error_handler(report);
    var worker = new Worker();
    worker.work();
    tick();
    log(LogLevel.Fatal, "fatal entry");
    return 0;
}
""");
        Assert.That(log, Is.EqualTo("[WARNING] from tick\n[FATAL] fatal entry\n"));
        Assert.That(output, Is.Empty);
    }

    [TestCase("log(3, \"x\");", "level argument of log must be an aloe.log.LogLevel value")]
    [TestCase("log(LogLevel.Info, 3);", "message argument of log must be a string")]
    [TestCase("log(LogLevel.Info);", "Expected")]
    [TestCase("log(LogLevel.Info, \"x\", 1);", "log takes (level: LogLevel, message: string)")]
    [TestCase("log_ex(LogLevel.Info, \"x\", 1);", "ex argument of log_ex must be an exception value")]
    [TestCase("log_ex(LogLevel.Info, \"x\");", "Expected")]
    public void InvalidArguments_AreRejected(string statement, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "import aloe.log.*;\n" + Main + "    " + statement + "\n    return 0;\n}\n"));
        Assert.That(error!.Message, Does.Contain(message));
    }

    [Test]
    public void LogWithoutImport_IsACompileErrorNamingTheImport()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "import aloe.log.LogLevel;\n" + Main + "    log(LogLevel.Info, \"x\");\n    return 0;\n}\n"));
        Assert.That(error!.Message, Does.Contain("import aloe.log.log"));
    }

    private static (string Log, string Output) Run(string source, Action<AloeLoggingSettings>? configure = null)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        settings.Logging.IncludeTimestamp = false;
        configure?.Invoke(settings.Logging);
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder(); vm.OutputWriter = line => output.AppendLine(line);
        var log = new StringBuilder(); vm.Logger.LineWriter = line => log.Append(line).Append('\n');
        vm.RunFromEntryPoint();
        return (log.ToString(), output.ToString().Replace("\r\n", "\n"));
    }
}
