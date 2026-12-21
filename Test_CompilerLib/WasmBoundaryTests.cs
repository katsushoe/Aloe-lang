using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0104: the host passes and receives strings, scalar arrays and decimals through exported functions.</summary>
public sealed partial class WasmPrintTests
{
    private const string BoundaryHost = Host + """

const e = instance.exports;
const str = text => { const s = e.aloe_string_new(text.length); for (let i = 0; i < text.length; i++) e.aloe_string_set_char(s, i, text.charCodeAt(i)); return s; };
const arr = (kind, values) => { const a = e[`aloe_${kind}_array_new`](values.length); values.forEach((v, i) => e[`aloe_${kind}_array_set`](a, i, v)); return a; };
const list = (kind, a, show = String) => { const out = []; for (let i = 0; i < e.aloe_array_length(a); i++) out.push(show(e[`aloe_${kind}_array_get`](a, i))); return out.join(','); };
const dec = (lo, mid, hi, flags) => e.aloe_decimal_new(lo, mid, hi, flags);
const bits = d => [0, 1, 2, 3].map(part => e.aloe_decimal_bits(d, part)).join(',');
const calls = [];
const call = f => { try { calls.push(String(f())); } catch (error) { calls.push(error instanceof WebAssembly.RuntimeError ? 'trap' : 'error:' + error.constructor.name); } };
output.length = 0;
""";

    private const string BoundaryFunctions = """
enum Mode { Off, On }
function greet(name: string): string { return "hi " + name; }
function sum(v: int[]): int { var t = 0; foreach (x in v) { t = t + x; } return t; }
function scale(v: float[], k: float): float[] { return [v[0] * k, v[1] * k]; }
function count(v: bool[]): int { var n = 0; foreach (x in v) { if (x) { n = n + 1; } } return n; }
function bytes(v: byte[]): int { var t = 0; foreach (x in v) { t = t + x; } return t; }
function firstChar(v: char[]): char { return v[0]; }
function names(v: string[]): string { return v[0] + "|" + v[1]; }
function words(): string[] { return ["a", "bc"]; }
function modes(v: Mode[]): int { return v.Length; }
function add(a: decimal, b: decimal): decimal { return a + b; }
function half(d: decimal): decimal { return d / 2.0:d; }
function show(d: decimal): void { print(d); }
""";

    private static List<string> RunBoundary(string vmMain, string script)
    {
        var source = BoundaryFunctions + "function main(args: string[]): int { " + vmMain + " return 0; }";
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var expected = new List<string>();
        vm.OutputWriter = expected.Add;
        vm.RunFromEntryPoint();
        using var actual = RunNode(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source))), BoundaryHost + script + "\nresult.calls = calls; result.printed = output;");
        Assert.That(actual.RootElement.GetProperty("printed").EnumerateArray().Select(v => v.GetString()), Is.EqualTo(expected), "printed by the VM");
        return actual.RootElement.GetProperty("calls").EnumerateArray().Select(v => v.GetString()!).ToList();
    }

    [Test]
    public void StringsCrossTheBoundary()
    {
        var calls = RunBoundary("print(greet(\"Aloe\")); print(greet(\"日本\"));",
            "call(() => read(e.greet(str('Aloe')))); call(() => read(e.greet(str('日本')))); call(() => e.greet(null)); output.push(calls[0], calls[1]);");
        Assert.That(calls, Is.EqualTo(new[] { "hi Aloe", "hi 日本", "trap" }));
    }

    [Test]
    public void ScalarArraysCrossTheBoundary()
    {
        var calls = RunBoundary("",
            "call(() => e.sum(arr('int', [1n, 2n, 40n]))); call(() => list('float', e.scale(arr('float', [1.5, -2]), 2)));" +
            "call(() => e.count(arr('bool', [1, 0, 5]))); call(() => e.bytes(arr('byte', [255, 256, 1]))); call(() => e.firstChar(arr('char', [0x10041])));" +
            "call(() => read(e.names(arr('string', [str('x'), str('y')])))); call(() => read(e.names(e.aloe_string_array_new(2))));" +
            "call(() => list('string', e.words(), read)); call(() => e.modes(arr('int', [0n, 1n])));" +
            "call(() => e.aloe_int_array_get(arr('int', [1n]), 1)); call(() => e.sum(null)); call(() => e.aloe_array_length(e.words()));");
        Assert.That(calls, Is.EqualTo(new[] { "43", "3,-4", "2", "256", "65", "x|y", "|", "a,bc", "2", "trap", "trap", "2" }));
    }

    [Test]
    public void DecimalsCrossTheBoundary()
    {
        var calls = RunBoundary("show(add(1.5:d, 0.25:d)); show(half(-5.0:d)); show(add(79228162514264337593543950335.0:d, 0.0:d));",
            "call(() => bits(e.add(dec(15, 0, 0, 1 << 16), dec(25, 0, 0, 2 << 16)))); e.show(e.add(dec(15, 0, 0, 1 << 16), dec(25, 0, 0, 2 << 16)));" +
            "call(() => bits(e.half(dec(5, 0, 0, 0x80000000 | 0)))); e.show(e.half(dec(50, 0, 0, (1 << 16) | 0x80000000)));" +
            "e.show(dec(-1, -1, -1, 0)); call(() => dec(1, 0, 0, 29 << 16)); call(() => dec(1, 0, 0, 1)); call(() => e.aloe_decimal_bits(dec(1, 0, 0, 0), 4));");
        Assert.That(calls, Is.EqualTo(new[] { "175,0,0,131072", "25,0,0,-2147418112", "trap", "trap", "trap" }));
    }

    [Test]
    public void OtherReferencesStayInside()
    {
        using var actual = RunNode(new AloeCompiler().CompileForWasm(
            "class Box { } function take(b: Box): int { return 1; } function list(): int() { return (1, 2); } function boxes(v: Box[]): int { return 1; } function nested(v: int[][]): int { return 1; } function main(args: string[]): int { return 0; }"), Host);
        Assert.That(actual.RootElement.GetProperty("exports").EnumerateArray().Select(v => v.GetString()),
            Has.None.AnyOf("take", "list", "boxes", "nested").And.None.StartsWith("aloe_array"));
    }
}
