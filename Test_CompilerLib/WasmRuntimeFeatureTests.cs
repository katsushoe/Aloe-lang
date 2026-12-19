using Aloe.CommonLib;
using Aloe.CommonLib.Constants;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0097 item 6: readLine, sleep, runtime constants and set_error_handler in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private static readonly string[] RuntimeInputs = { "first", "日本語😀" };

    private const string RuntimeHost = """
const output = [];
const inputs = ['first', '日本語😀'];
let instance;
const read = value => {
 let text = '';
 for (let i = 0; i < instance.exports.aloe_string_length(value); i++) text += String.fromCharCode(instance.exports.aloe_string_char(value, i));
 return text;
};
const make = text => {
 const value = instance.exports.aloe_string_new(text.length);
 for (let i = 0; i < text.length; i++) instance.exports.aloe_string_set_char(value, i, text.charCodeAt(i));
 return value;
};
const number = value => output.push(String(value));
instance = new WebAssembly.Instance(module, { aloe: {
 print_int: number, print_float: number, print_byte: number,
 print_bool(value) { output.push(value ? 'true' : 'false'); },
 print_char(value) { output.push(String.fromCharCode(value)); },
 print_string(value) { output.push(read(value)); },
 read_line() { return inputs.length > 0 ? make(inputs.shift()) : null; },
 sleep(ms) { output.push('sleep ' + ms); }
} });
let value;
try { value = String(instance.exports.main()); }
catch (error) { if (!(error instanceof WebAssembly.RuntimeError)) throw error; value = 'trap'; }
result = { output, value, imports: WebAssembly.Module.imports(module).map(i => i.module + '.' + i.name) };
""";

    private const string ReportTypes = """
import aloe.log.LogLevel;
exception Failed { }
function onFatal(level: LogLevel, message: string, ex: ExceptionInfo): void { print(level); print(message); print(ex.TypeName); print(ex.Message); }
function onOther(level: LogLevel, message: string, ex: ExceptionInfo): void { print("other"); }
function onBad(level: LogLevel, message: string, ex: ExceptionInfo): void { print("bad"); var y = 1 / 0; print("unreached"); }

""";

    [TestCase("var a = readLine(); print(a); print(readLine()); let rest: string = readLine(); print(rest == \"\"); print(rest + \"|\");", TestName = "WasmRuntime_ReadLine")]
    [TestCase("print(readLine() + \"!\"); print(readLine() == \"\"); print(readLine() == \"\");", TestName = "WasmRuntime_ReadLineInExpressions")]
    [TestCase("sleep(0); sleep(25); print(1);", TestName = "WasmRuntime_Sleep")]
    [TestCase("try { sleep(-1); print(0); } catch (e: Exception) { print(e.TypeName); print(e.Message); } sleep(3);", TestName = "WasmRuntime_SleepRejectsNegative")]
    public void RuntimeFeaturesMatchTheVm(string body)
    {
        var source = "function main(args: string[]): int { " + body + " return 0; }";
        var (expected, failed) = RunRuntimeVm(source);
        Assert.That(failed, Is.False);
        using var actual = RunNode(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source))), RuntimeHost);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("0"));
        Assert.That(Strings(actual, "output"), Is.EqualTo(expected));
    }

    [Test]
    public void RuntimeConstantsHaveTheBrowserValues()
    {
        const string source = "function main(args: string[]): int { print(ALOE_OS); print(ALOE_TARGET); print(ALOE_BINDIR); print(ALOE_PLUGINDIR); print(ALOE_DIR_SEPARATOR); print(ALOE_MAX_PATHLEN); print(ALOE_MAX_PATHLEN + 1); return 0; }";
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source), RuntimeHost);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("0"));
        Assert.That(Strings(actual, "output"), Is.EqualTo(new[] { "Unknown", "wasm", "", "", "", "0", "1" }));
        Assert.That(Strings(actual, "imports"), Has.None.Contains("runtime"));
        // the VM still asks the executing runtime
        Assert.That(new AloeCompiler().Compile(source).Code.Count(i => i.Opcode == EnumOpcode.Syscall && i.Operand0 == (int)EnumSyscall.RuntimeConstant), Is.EqualTo(7));
    }

    [Test]
    public void ModulesWithoutRuntimeFeaturesImportNothingNew()
    {
        using var actual = RunNode(new AloeCompiler().CompileForWasm("function main(args: string[]): int { print(1); return 0; }"), RuntimeHost);
        Assert.That(Strings(actual, "imports"), Is.EqualTo(new[] { "aloe.print_int" }));
    }

    [TestCase("set_error_handler(onFatal); var x = 1 / 0;", true, TestName = "WasmRuntime_HandlerRuntimeFailure")]
    [TestCase("set_error_handler(onFatal); throw Failed { Message: \"boom\" };", true, TestName = "WasmRuntime_HandlerThrownException")]
    [TestCase("set_error_handler(onFatal); try { var x = 1 / 0; } catch (e: ZeroDivisionException) { print(e.TypeName); throw; }", true, TestName = "WasmRuntime_HandlerRethrownValue")]
    [TestCase("set_error_handler(onFatal); try { throw Failed { Message: \"inner\" }; } catch { print(5); } var x = 1 / 0;", true, TestName = "WasmRuntime_HandlerAfterCaughtThrow")]
    [TestCase("set_error_handler(onFatal, LogLevel.Error | LogLevel.Fatal); var x = 1 / 0;", true, TestName = "WasmRuntime_HandlerLevelsWithFatal")]
    [TestCase("set_error_handler(onFatal, LogLevel.Error); var x = 1 / 0;", true, TestName = "WasmRuntime_HandlerLevelsWithoutFatal")]
    [TestCase("set_error_handler(onFatal); set_error_handler(onOther); var x = 1 / 0;", true, TestName = "WasmRuntime_HandlerLastRegistrationWins")]
    [TestCase("set_error_handler(onFatal); clear_error_handler(); var x = 1 / 0;", true, TestName = "WasmRuntime_HandlerCleared")]
    [TestCase("set_error_handler(onBad); var x = 1 / 0;", true, TestName = "WasmRuntime_HandlerFailureIgnored")]
    [TestCase("set_error_handler(onFatal); try { var x = 1 / 0; } catch (e: ZeroDivisionException) { print(e.Message); } print(2);", false, TestName = "WasmRuntime_HandlerNotCalledForCaught")]
    [TestCase("set_error_handler(onFatal); print(3);", false, TestName = "WasmRuntime_HandlerNotCalledOnSuccess")]
    public void ErrorHandlerMatchesTheVm(string body, bool fails)
    {
        var source = ReportTypes + "function main(args: string[]): int { " + body + " return 0; }";
        var (expected, failed) = RunRuntimeVm(source);
        Assert.That(failed, Is.EqualTo(fails));
        using var actual = RunNode(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source))), RuntimeHost);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo(fails ? "trap" : "0"));
        Assert.That(Strings(actual, "output"), Is.EqualTo(expected));
    }

    [Test]
    public void ErrorHandlerCannotChangeWhileTickRunsInVmAndDirectWasm()
    {
        const string source = ReportTypes + """
function register(): void { set_error_handler(onOther); }
task Worker { method run(): void { register(); this.stop(); } }
function main(args: string[]): int {
    set_error_handler(onFatal);
    var worker = new Worker(); worker.start();
    try { tick(); } catch (e: Exception) { print(e.TypeName); print(e.Message); }
    register(); print(4);
    var x = 1 / 0;
    return 0;
}
""";
        var (expected, failed) = RunRuntimeVm(source);
        Assert.That(failed, Is.True);
        Assert.That(expected, Does.Contain("other"));
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source), RuntimeHost);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
        Assert.That(Strings(actual, "output"), Is.EqualTo(expected));
    }

    private static (List<string> Output, bool Failed) RunRuntimeVm(string source)
    {
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var output = new List<string>();
        var inputs = new Queue<string>(RuntimeInputs);
        vm.OutputWriter = output.Add;
        vm.InputReader = () => inputs.Count > 0 ? inputs.Dequeue() : null;
        vm.SleepHandler = ms => output.Add("sleep " + ms);
        try
        {
            vm.RunFromEntryPoint();
        }
        catch (Exception)
        {
            return (output, true);
        }
        return (output, false);
    }
}
