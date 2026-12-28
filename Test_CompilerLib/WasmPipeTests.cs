using System.Diagnostics;
using System.Text.Json;
using Aloe.Aloe2Wasm;
using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0093 (W16): pipes and user filters give the VM's output and scheduling order in direct WASM (JSPI).</summary>
public sealed partial class WasmPipeTests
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

    private const string StringFilters = """
function main(args: string[]): int {
    let src: pipe<string> = pipe<string>.create();
    let low: pipe<string> = pipe<string>.create();
    let up: pipe<string> = pipe<string>.create(1);
    let t1: pipe<string> = pipe<string>.create();
    let t2: pipe<string> = pipe<string>.create();
    let t3: pipe<string> = pipe<string>.create();
    src |: tolower | low;
    low |: toupper | up;
    src.write("Hello ÜBER Straße İstanbul ǅ ΣΑΣ 𐐀𐐨");
    src.write("  Mixed Case  ");
    src.close();
    foreach (v in up) { print(v); }
    let a: pipe<string> = pipe<string>.create();
    a |: ltrim | t1;
    t1 |: rtrim | t2;
    a.write(" \t　 inner text   "); a.close();
    foreach (v in t2) { print("[" + v + "]"); }
    let b: pipe<string> = pipe<string>.create();
    let c1: pipe<string> = pipe<string>.create();
    let c2: pipe<string> = pipe<string>.create();
    let c3: pipe<string> = pipe<string>.create();
    let c4: pipe<string> = pipe<string>.create();
    b |: trim | c1;
    b.write("  x y  "); b.write(""); b.write("   "); b.close();
    foreach (v in c1) { print("<" + v + ">"); }
    let d: pipe<string> = pipe<string>.create();
    let e: pipe<string> = pipe<string>.create();
    let f: pipe<string> = pipe<string>.create();
    let g: pipe<string> = pipe<string>.create();
    d |: camelcase | e;
    d.write("hello big WORLD"); d.write("  ÉCOLE élève  "); d.write(""); d.write("𐐨abc DEF"); d.close();
    foreach (v in e) { print(v); }
    let h: pipe<string> = pipe<string>.create();
    h |: pascalcase | f;
    h.write("hello big WORLD"); h.write("x"); h.close();
    foreach (v in f) { print(v); }
    let k: pipe<string> = pipe<string>.create();
    k |: snakecase | g;
    k.write("Hello Big WORLD"); k.write(" one "); k.close();
    foreach (v in g) { print(v); }
    let q: pipe<string> = pipe<string>.create();
    q |: quote_meta | c2;
    q.write("a.b*c?(d)[e]{f}|g^h$i#j k\tl\nm\\n"); q.close();
    foreach (v in c2) { print(v); }
    let hs: pipe<string> = pipe<string>.create();
    hs |: htmlspecialchars | c3;
    c3 |: htmlspecialchars_decode | c4;
    hs.write("<a href=\"x\">Tom & 'Jerry'</a> &amp;"); hs.close();
    foreach (v in c4) { print(v); }
    return 0;
}
""";

    private const string MatchJoinLineAndUrlFilters = """
function main(args: string[]): int {
    let src: pipe<string> = pipe<string>.create(1);
    let out: pipe<string> = pipe<string>.create(1);
    src |: startswith: "ERROR" |: contains: "detail=" |: strstr: "detail=" | out;
    src.write("ERROR detail=first");
    src.write("INFO detail=ignored");
    src.write("ERROR message=ignored");
    src.write("ERROR detail=second");
    src.close();
    foreach (v in out) { print(v); }
    let j: pipe<string> = pipe<string>.create(2);
    let jo: pipe<string> = pipe<string>.create(1);
    j |: join: ", " | jo;
    j.write("a"); j.write("b"); j.write(""); j.write("d"); j.close();
    foreach (v in jo) { print(v); }
    let ls: pipe<string> = pipe<string>.create();
    let lo: pipe<string> = pipe<string>.create(1);
    ls |: lineSplit | lo;
    ls.write("one\r"); ls.write("\ntwo\n\nlast"); ls.close();
    foreach (v in lo) { print("{" + v + "}"); }
    let u: pipe<string> = pipe<string>.create();
    let ue: pipe<string> = pipe<string>.create();
    let ud: pipe<string> = pipe<string>.create();
    u |: urlencode | ue;
    u.write("a b&c=d/é~-._𐐨"); u.close();
    foreach (v in ue) { print(v); }
    let u2: pipe<string> = pipe<string>.create();
    u2 |: urldecode | ud;
    u2.write("a%20b%26c%3Dd%2F%C3%A9~-._%F0%90%90%A8+x%2f"); u2.close();
    foreach (v in ud) { print(v); }
    let st: pipe<string> = pipe<string>.create();
    let so: pipe<string> = pipe<string>.create();
    st |: strip_tags | so;
    st.write("<p class=\"a>b\">Hi <b>there</b><!-- c --> 1 < 2 <br/> <1x> <!doctype html><?xml v?> end</p"); st.write("<a"); st.close();
    foreach (v in so) { print(v); }
    return 0;
}
""";

    private const string ByteFilters = """
function main(args: string[]): int {
    let b: pipe<byte> = pipe<byte>.create(1);
    let hx: pipe<string> = pipe<string>.create();
    b |: bin2hex | hx;
    b.write(to_byte(0)); b.write(to_byte(171)); b.write(to_byte(255)); b.write(to_byte(16)); b.close();
    foreach (v in hx) { print(v); }
    let b2: pipe<byte> = pipe<byte>.create();
    let b64: pipe<string> = pipe<string>.create();
    let back: pipe<byte> = pipe<byte>.create(2);
    b2 |: base64encode | b64;
    var i = 0;
    while (i < 7) { b2.write(to_byte(i * 37)); i = i + 1; }
    b2.close();
    var text = "";
    foreach (v in b64) { print(v); text = v; }
    let s: pipe<string> = pipe<string>.create(1);
    s |: base64decode | back;
    s.write(" AAEC\r\n"); s.write("Aw=="); s.close();
    var sum = 0;
    foreach (v in back) { print(v); sum = sum + v; }
    let ub: pipe<byte> = pipe<byte>.create();
    let us: pipe<string> = pipe<string>.create();
    ub |: utf8 | us;
    ub.write(to_byte(0xC3)); ub.write(to_byte(0xA9)); ub.write(to_byte(0x41)); ub.write(to_byte(0xF0)); ub.write(to_byte(0x90)); ub.write(to_byte(0x90)); ub.write(to_byte(0xA8)); ub.close();
    foreach (v in us) { print(v); }
    let eb: pipe<byte> = pipe<byte>.create();
    let es: pipe<string> = pipe<string>.create();
    eb |: base64encode | es;
    eb.close();
    foreach (v in es) { print("[" + v + "]"); }
    return 0;
}
""";

    private const string BadBase64 = """
function main(args: string[]): int {
    let s: pipe<string> = pipe<string>.create();
    let o: pipe<byte> = pipe<byte>.create();
    s |: base64decode | o;
    s.write("QUJD"); s.write("x"); s.close();
    try { foreach (v in o) { print(v); } } catch { print("caught"); }
    return 0;
}
""";

    private const string BadUtf8 = """
function main(args: string[]): int {
    let s: pipe<byte> = pipe<byte>.create();
    let o: pipe<string> = pipe<string>.create();
    s |: utf8 | o;
    s.write(to_byte(0xC0)); s.write(to_byte(0x80)); s.close();
    foreach (v in o) { print(v); }
    return 0;
}
""";

    private const string BadPercentEscape = """
function main(args: string[]): int {
    let s: pipe<string> = pipe<string>.create();
    let o: pipe<string> = pipe<string>.create();
    s |: urldecode | o;
    s.write("ok%41"); s.write("bad%4"); s.close();
    foreach (v in o) { print(v); }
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
    [TestCase(StringFilters, TestName = "WasmPipe_StandardStringFilters")]
    [TestCase(MatchJoinLineAndUrlFilters, TestName = "WasmPipe_StandardMatchJoinLineAndUrlFilters")]
    [TestCase(ByteFilters, TestName = "WasmPipe_StandardByteFilters")]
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

    [TestCase(FilterFailure, TestName = "WasmPipe_UserFilterFailureTraps")]
    [TestCase(BadBase64, TestName = "WasmPipe_Base64DecodeFailureTraps")]
    [TestCase(BadUtf8, TestName = "WasmPipe_Utf8FailureTraps")]
    [TestCase(BadPercentEscape, TestName = "WasmPipe_UrlDecodeFailureTraps")]
    public void UncaughtFilterFailureFailsInVmAndTrapsInDirectWasm(string source)
    {
        var (expected, failure) = RunVm(source);
        Assert.That(failure, Is.Not.Null);
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source));
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
        Assert.That(Output(actual), Is.EqualTo(expected));
    }

    // Decision 0125: the Task clock and the call depth of pipes need separate locals, and exit() fails outside main.
    [TestCase("task W { method run(): void { try { delete this; } finally { try { throw Exception { Message: \"inside\" }; } catch (e: Exception) { print(e.Message); } print(\"after\"); } } }",
        "var w = new W(); w.start(); tick();", TestName = "WasmPipe_CatchDuringATaskDeletion")]
    [TestCase("function quit(): void { exit(3); } filter leave { in: pipe<int>; out: pipe<int>; bound(input, output) { foreach (v in input) { try { quit(); } catch (e: Exception) { print(e.TypeName); print(e.Message); } output.write(v); } output.close(); } }",
        "a.write(1); a.close(); a |: leave | b; foreach (v in b) { print(v); }", TestName = "WasmPipe_ExitInAFilterThrows")]
    public void PipeModulesFollowTheVm(string declaration, string body)
    {
        var source = declaration + " function main(args: string[]): int { let a: pipe<int> = pipe<int>.create(); let b: pipe<int> = pipe<int>.create(); " + body + " print(\"end\"); return 0; }";
        var (expected, failure) = RunVm(source);
        Assert.That(failure, Is.Null);
        Assert.That(expected, Has.Count.GreaterThan(2));
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source));
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("0"));
        Assert.That(Output(actual), Is.EqualTo(expected));
    }

    [TestCase("let a: pipe<byte> = pipe<byte>.create(); let b: pipe<byte> = pipe<byte>.create(); a |: shuffle | b;", TestName = "WasmPipe_ShuffleStaysACompileError")]
    public void UnsupportedPipeUsesAreCompileErrors(string body)
    {
        var module = new AloeCompiler().CompileForWasm("function main(args: string[]): int { " + body + " return 0; }");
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
 exit(code) { throw new Error('exit ' + code); },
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
