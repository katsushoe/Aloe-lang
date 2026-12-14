using System.Diagnostics;
using System.Text.Json;
using Aloe.Aloe2Wasm;
using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0093 (W16): pipes and user filters give the VM's output and scheduling order in direct WASM (JSPI).</summary>
public sealed class WasmPipeTests
{
    private const string UnboundedWriteCloseRead = """
filter doubleValues {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) {
            print("fin");
            print(value);
            output.write(value * 2);
        }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let result: pipe<int> = pipe<int>.create();
    source |: doubleValues | result;
    print("w1"); source.write(1);
    print("w2"); source.write(2);
    print("close"); source.close();
    foreach (v in result) { print("main"); print(v); }
    return 0;
}
""";

    private const string CapacityOneInterleaves = """
filter echo {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { print("fin"); print(value); output.write(value * 2); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create(1);
    let result: pipe<int> = pipe<int>.create(1);
    source |: echo | result;
    print("w1"); source.write(1);
    print("w2"); source.write(2);
    print("w3"); source.write(3);
    print("close"); source.close();
    foreach (v in result) { print("main"); print(v); }
    return 0;
}
""";

    private const string FilterRunsAfterMain = """
filter echo {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { print("fin"); print(value); output.write(value * 2); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let result: pipe<int> = pipe<int>.create();
    source |: echo | result;
    source.write(1); source.close();
    print("main end");
    return 0;
}
""";

    private const string ChainedFiltersAcrossQuanta = """
filter noisy {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) {
            var k = 0;
            while (k < 37) { if (k % 5 == 0) { k = k + 2; } else { k = k + 1; } }
            if (value % 7 == 0) { print("f"); print(value); }
            output.write(value + 1000);
        }
        output.close();
    }
}
filter twice {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) {
            try { if (value % 11 == 0) { var z = value / 0; } } catch (e: ZeroDivisionException) { print("z"); }
            output.write(value * 2);
        }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create(3);
    let result: pipe<int> = pipe<int>.create();
    source |: noisy | filter(twice) | result;
    var i = 0;
    while (i < 120) {
        var j = 0;
        while (j < 9) { j = j + 1; }
        if (i % 13 == 0) { print("m"); print(i); }
        source.write(i);
        i = i + 1;
    }
    source.close();
    var sum = 0;
    foreach (v in result) { sum = sum + v; if (v % 50 == 0) { print("r"); print(v); } }
    print(sum);
    return 0;
}
""";

    private const string StringsAndPipeErrors = """
filter echo {
    in: pipe<string>;
    out: pipe<string>;
    bound(input, output) {
        foreach (value in input) { print("e:" + value); output.write(value + "!"); }
    }
}
function main(args: string[]): int {
    let a: pipe<string> = pipe<string>.create(1);
    let b: pipe<string> = pipe<string>.create();
    a |: echo | b;
    a.write("x"); a.write("y");
    a.close();
    try { a.write("late"); } catch (e: VmException) { print(e.Message); }
    try { let bad: pipe<int> = pipe<int>.create(0); } catch (e: VmException) { print(e.Message); }
    print("done");
    return 0;
}
""";

    private const string QuantumPreemption = """
filter slow {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) {
            var n = 0; var t = 0;
            while (n < 400) { t = t + n; n = n + 1; }
            print(value); output.write(t);
        }
        output.close();
    }
}
function main(args: string[]): int {
    let s: pipe<int> = pipe<int>.create();
    let r: pipe<int> = pipe<int>.create();
    s |: slow | r;
    var i = 0;
    while (i < 6) { s.write(i); var w = 0; while (w < 300) { w = w + 1; } print(100 + i); i = i + 1; }
    s.close();
    foreach (v in r) { print(v); }
    return 0;
}
""";

    private const string CallsAndSynchronousMembers = """
class Utility { public static method spin(n: int): int { var t = 0; var i = 0; while (i < n) { t = t + i; i = i + 1; } return t; } }
class Box { public property Value: int { get { var i = 0; while (i < 300) { i = i + 1; } return i; } } }
function work(n: int): int { var t = 0; var i = 0; while (i < n) { t = t + 2; i = i + 1; } return t; }
filter stage {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        var box = new Box();
        foreach (value in input) {
            try { print(work(value * 40)); } finally { print("fin"); }
            print(Utility.spin(250) + box.Value);
            output.write(value);
        }
        output.close();
    }
}
function main(args: string[]): int {
    let s: pipe<int> = pipe<int>.create(2);
    let r: pipe<int> = pipe<int>.create();
    s |: stage | r;
    var i = 0;
    while (i < 8) { s.write(i); print(work(77) + Utility.spin(90)); i = i + 1; }
    s.close();
    foreach (v in r) { print(v); }
    return 0;
}
""";

    private const string Deadlock = """
filter doubleValues {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) {
            print("fin");
            print(value);
            output.write(value * 2);
        }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let result: pipe<int> = pipe<int>.create();
    source |: doubleValues | result;
    print("w1"); source.write(1);
    print("w2"); source.write(2);

    foreach (v in result) { print("main"); print(v); }
    return 0;
}
""";

    private const string FilterFailure = """
filter boom {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { print(value); var z = 10 / value; output.write(z); }
        output.close();
    }
}
function main(args: string[]): int {
    let s: pipe<int> = pipe<int>.create();
    let r: pipe<int> = pipe<int>.create();
    let unused: pipe<int> = pipe<int>.create();
    let sink: pipe<int> = pipe<int>.create();
    unused |: boom | sink;
    s |: boom | r;
    s.write(2); s.write(0); s.close();
    foreach (v in r) { print(v); }
    return 0;
}
""";

    [TestCase(UnboundedWriteCloseRead, TestName = "WasmPipe_UnboundedWriteCloseRead")]
    [TestCase(CapacityOneInterleaves, TestName = "WasmPipe_CapacityOneInterleaves")]
    [TestCase(FilterRunsAfterMain, TestName = "WasmPipe_FilterRunsAfterMain")]
    [TestCase(ChainedFiltersAcrossQuanta, TestName = "WasmPipe_ChainedFiltersAcrossQuanta")]
    [TestCase(StringsAndPipeErrors, TestName = "WasmPipe_StringsAndPipeErrors")]
    [TestCase(QuantumPreemption, TestName = "WasmPipe_QuantumPreemption")]
    [TestCase(CallsAndSynchronousMembers, TestName = "WasmPipe_CallsAndSynchronousMembers")]
    public void PipesMatchTheVm(string source)
    {
        var (expected, failure) = RunVm(source);
        Assert.That(failure, Is.Null);
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source));
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("0"));
        Assert.That(Output(actual), Is.EqualTo(expected));
    }

    [Test]
    public void DeadlockReportsTheVmMessage()
    {
        var (expected, failure) = RunVm(Deadlock);
        Assert.That(failure, Does.StartWith("Pipe scheduler deadlock"));
        using var actual = RunNode(new AloeCompiler().CompileForWasm(Deadlock));
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("error: " + failure));
        Assert.That(Output(actual), Is.EqualTo(expected));
    }

    [Test]
    public void UncaughtFilterFailureFailsInVmAndTrapsInDirectWasm()
    {
        var (expected, failure) = RunVm(FilterFailure);
        Assert.That(failure, Is.Not.Null);
        using var actual = RunNode(new AloeCompiler().CompileForWasm(FilterFailure));
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
        Assert.That(Output(actual), Is.EqualTo(expected));
    }

    [TestCase("let a: pipe<string> = pipe<string>.create(); let b: pipe<string> = pipe<string>.create(); a |: toupper | b;", TestName = "WasmPipe_StandardFiltersAreLater")]
    [TestCase("let a: pipe<Result<int>> = pipe<Result<int>>.create();", TestName = "WasmPipe_ResultPipesAreUnsupported")]
    public void UnsupportedPipeUsesAreCompileErrors(string body)
    {
        var module = new AloeCompiler().CompileForWasm("function main(args: string[]): int { " + body + " return 0; }");
        Assert.That(() => new AloeWasmCompiler().Compile(module), Throws.TypeOf<NotSupportedException>());
    }

    [Test]
    public void PipesWithTasksAreUnsupported()
    {
        var module = new AloeCompiler().CompileForWasm("task Worker { method run(): void { } } function main(args: string[]): int { var w = new Worker(); let a: pipe<int> = pipe<int>.create(); a.close(); return 0; }");
        Assert.That(() => new AloeWasmCompiler().Compile(module), Throws.TypeOf<NotSupportedException>());
    }

    private static (List<string> Output, string? Failure) RunVm(string source)
    {
        var output = new List<string>();
        var vm = new AloeVm(new AloeCompiler().Compile(source)) { OutputWriter = output.Add };
        try
        {
            vm.RunFromEntryPoint();
            Assert.That(vm.Pop().AsInt, Is.Zero);
            return (output, null);
        }
        catch (Exception exception) { return (output, exception.Message); }
    }

    private static IEnumerable<string?> Output(JsonDocument document)
        => document.RootElement.GetProperty("output").EnumerateArray().Select(value => value.GetString());

    private static JsonDocument RunNode(Module module)
    {
        const string host = """
const output = [];
let instance;
const read = value => {
 let text = '';
 for (let i = 0; i < instance.exports.aloe_string_length(value); i++) text += String.fromCharCode(instance.exports.aloe_string_char(value, i));
 return text;
};
const number = value => output.push(String(value));
const pipes = createAloePipeScheduler();
instance = new WebAssembly.Instance(new WebAssembly.Module(Buffer.from(require('node:fs').readFileSync(0, 'utf8'), 'base64')), { aloe: {
 print_int: number, print_float: number, print_byte: number,
 print_bool(value) { output.push(value ? 'true' : 'false'); },
 print_char(value) { output.push(String.fromCharCode(value)); },
 print_string(value) { output.push(read(value)); },
 ...pipes.imports
} });
pipes.run(instance).then(
 value => process.stdout.write(JSON.stringify({ output, value: String(value) })),
 error => process.stdout.write(JSON.stringify({ output, value: error instanceof WebAssembly.RuntimeError ? 'trap' : 'error: ' + error.message })));
""";
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("ALOE_TEST_NODE") ?? "node")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add(AloeWasmCompiler.PipeSchedulerScript + "\n" + host);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start Node.js WASM test engine.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(Convert.ToBase64String(new AloeWasmCompiler().Compile(module)));
        process.StandardInput.Close();
        if (!process.WaitForExit(60000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Node.js pipe tests exceeded 60 seconds.");
        }
        Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
        return JsonDocument.Parse(stdout.GetAwaiter().GetResult());
    }
}
