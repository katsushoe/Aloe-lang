using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0086 (W14): extern static methods, log/log_ex and exit() call host imports in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    public enum HostKey { Left, Right, F11 }

    private const string HostLibrary = """
namespace neon;
import aloe.log.*;
enum Key { Left, Right, F11 }
exception Failed { }
class Input {
    extern static method isDown(key: Key): bool;
    extern static method mouseX(): float;
    extern static method scale(value: int, factor: float): int;
    extern static method greet(name: string): string;
    extern static method beep(): void;
    extern static method fail(): int;
}

""";

    // The host side of decision 0086: aloe_extern holds the implementations; aloe.error_message turns a thrown
    // JavaScript value into an Aloe string with aloe_string_new / aloe_string_set_char.
    private const string ImportHost = """
const output = [], logs = [];
let instance, exitCode = null;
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
const levels = { 1: 'FATAL', 2: 'ERROR', 4: 'WARNING', 8: 'INFO', 16: 'DEBUG', 32: 'TRACE' };
const number = value => output.push(String(value));
const exitSignal = {};
instance = new WebAssembly.Instance(module, {
 aloe: {
  print_int: number, print_float: number, print_byte: number,
  print_bool(value) { output.push(value ? 'true' : 'false'); },
  print_char(value) { output.push(String.fromCharCode(value)); },
  print_string(value) { output.push(read(value)); },
  log(level, text) { logs.push(`[${levels[level]}] ${read(text)}`); },
  exit(code) { exitCode = code; throw exitSignal; },
  js_tag: WebAssembly.JSTag,
  error_message(error) { return make(error instanceof Error ? `${error.name}: ${error.message}` : String(error)); }
 },
 aloe_extern: {
  'neon.Input.isDown': key => key === 2n,
  'neon.Input.mouseX': () => 12.5,
  'neon.Input.scale': (value, factor) => BigInt(Math.trunc(Number(value) * factor)),
  'neon.Input.greet': name => make('hi ' + read(name)),
  'neon.Input.beep': () => output.push('beep'),
  'neon.Input.fail': () => { throw new RangeError('bad key'); }
 }
});
let value;
try { value = String(instance.exports.main()); }
catch (error) {
 if (error === exitSignal) value = 'exit';
 else if (error instanceof WebAssembly.RuntimeError) value = 'trap';
 else if (error instanceof Error) value = 'host:' + error.message;
 else throw error;
}
result = { output, logs, value, exitCode, imports: WebAssembly.Module.imports(module).map(i => `${i.module}.${i.name}:${i.kind}`), exports: Object.keys(instance.exports) };
""";

    private AloeExternRegistry HostRegistry(List<string> output) => new AloeExternRegistry()
        .Register("neon.Input.isDown", (HostKey key) => key == HostKey.F11)
        .Register("neon.Input.mouseX", () => 12.5)
        .Register("neon.Input.scale", (long value, double factor) => (long)(value * factor))
        .Register("neon.Input.greet", (string name) => "hi " + name)
        .Register("neon.Input.beep", () => output.Add("beep"))
        .Register("neon.Input.fail", new Func<long>(() => throw new ArgumentException("bad key")));

    private (List<string> Output, List<string> Logs, AloeVm Vm) RunHostVm(string source)
    {
        var output = new List<string>();
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false; settings.Logging.IncludeTimestamp = false;
        var vm = new AloeVm(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source))), settings, HostRegistry(output));
        vm.OutputWriter = output.Add;
        var logs = new List<string>();
        vm.Logger.LineWriter = logs.Add;
        vm.RunFromEntryPoint();
        return (output, logs, vm);
    }

    private static System.Text.Json.JsonDocument RunHostWasm(string source)
        => RunNode(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source))), ImportHost);

    private static string HostProgram(string body) => HostLibrary + $$"""
function main(args: string[]): int { {{body}} return 42; }
""";

    private static string[] Strings(System.Text.Json.JsonDocument document, string property)
        => document.RootElement.GetProperty(property).EnumerateArray().Select(v => v.GetString()!).ToArray();

    [TestCase("print(Input.isDown(Key.F11)); print(Input.isDown(Key.Left)); print(Input.mouseX()); print(Input.scale(10, 2.5)); Input.beep();",
        TestName = "WasmHost_ScalarExterns")]
    [TestCase("print(Input.greet(\"aloe\")); var s = Input.greet(\"\"); print(s + \"!\");", TestName = "WasmHost_StringExterns")]
    [TestCase("log(LogLevel.Info, \"hello\"); log(LogLevel.Warn, \"w\" + \"x\"); print(1);", TestName = "WasmHost_Log")]
    [TestCase("try { throw Failed { Message: \"denied\" }; } catch (e: Failed) { log_ex(LogLevel.Error, \"save\", e); }", TestName = "WasmHost_LogEx")]
    [TestCase("try { log(LogLevel.Error | LogLevel.Warn, \"x\"); } catch (e: VmException) { print(e.Message); }", TestName = "WasmHost_LogLevelFailure")]
    [TestCase("try { print(Input.fail()); } catch (e: HostException) { print(e.TypeName); } print(Input.scale(3, 1.0));", TestName = "WasmHost_HostExceptionCaught")]
    public void HostImportsMatchTheVm(string body)
    {
        var source = HostProgram(body);
        var (expected, expectedLogs, vm) = RunHostVm(source);
        Assert.That(vm.Pop().AsInt, Is.EqualTo(42));
        using var actual = RunHostWasm(source);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("42"));
        Assert.That(Strings(actual, "output"), Is.EqualTo(expected));
        Assert.That(Strings(actual, "logs"), Is.EqualTo(expectedLogs));
    }

    [Test]
    public void HostExceptionMessage_IsTheHostsErrorText()
    {
        var source = HostProgram("try { var x = Input.fail(); print(x); } catch (e: HostException) { print(e.Message); }");
        Assert.That(RunHostVm(source).Output, Is.EqualTo(new[] { "System.ArgumentException: bad key" }));
        using var actual = RunHostWasm(source);
        Assert.That(Strings(actual, "output"), Is.EqualTo(new[] { "RangeError: bad key" }));
    }

    [Test]
    public void UncaughtHostException_PassesThroughAModuleWithoutExceptionHandling()
    {
        using var actual = RunHostWasm(HostLibrary.Replace("exception Failed { }\n", "") + "function main(args: string[]): int { return Input.fail(); }\n");
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("host:bad key"));
        Assert.That(Strings(actual, "imports"), Does.Not.Contain("aloe.js_tag:tag"));
    }

    [Test]
    public void UncaughtHostException_TrapsInAModuleWithExceptionHandling()
    {
        var source = HostProgram("try { print(1); } catch { print(2); } print(Input.fail());");
        Assert.That(() => RunHostVm(source), Throws.InstanceOf<HostException>());
        using var actual = RunHostWasm(source);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
        Assert.That(Strings(actual, "imports"), Does.Contain("aloe.js_tag:tag"));
        Assert.That(Strings(actual, "imports"), Does.Contain("aloe.error_message:function"));
    }

    [Test]
    public void Exit_CallsTheHost_AndSkipsCatchAndFinally()
    {
        var source = HostProgram("print(1); try { exit(3); } catch { print(\"caught\"); } finally { print(\"finally\"); } print(2);");
        var (output, _, vm) = RunHostVm(source);
        Assert.That(output, Is.EqualTo(new[] { "1" }));
        Assert.That(vm.ExitCode, Is.EqualTo(3));
        using var actual = RunHostWasm(source);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("exit"));
        Assert.That(actual.RootElement.GetProperty("exitCode").GetInt32(), Is.EqualTo(3));
        Assert.That(Strings(actual, "output"), Is.EqualTo(new[] { "1" }));
    }

    [Test]
    public void ScalarModule_ImportsOnlyWhatItUses_AndNeedsNoWasmGc()
    {
        using var actual = RunHostWasm("namespace neon;\nclass Input { extern static method scale(value: int, factor: float): int; extern static method beep(): void; }\n" +
            "function main(args: string[]): int { return Input.scale(4, 2.0); }\n");
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("8"));
        Assert.That(Strings(actual, "imports"), Is.EqualTo(new[] { "aloe_extern.neon.Input.scale:function" }));
        Assert.That(Strings(actual, "exports"), Does.Not.Contain("Input.scale"));
        Assert.That(Strings(actual, "exports"), Does.Not.Contain("aloe_string_length"));
    }

    [TestCase("class C { extern static method f(): int; public static method g(): int { return 1; } }")]
    [TestCase("class C { field n: int = 0; extern static method f(): int; }")]
    [TestCase("class C { public method run(): void { } }")]
    public void ClassesWithOtherMembers_CompileSinceDecision0089(string declaration)
        // Decision 0089 (13a): ordinary class members compile to direct WASM, next to extern static methods.
        => Assert.DoesNotThrow(() => new Aloe.Aloe2Wasm.AloeWasmCompiler().Compile(new AloeCompiler().CompileForWasm(declaration + "\nfunction main(args: string[]): int { return 0; }")));
}
