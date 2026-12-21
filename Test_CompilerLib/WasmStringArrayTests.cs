using Aloe.Aloe2Wasm;
using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0081 (W12): strings and arrays produce the same output in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string Host = """
const output = [];
const read = value => {
 let text = '';
 for (let i = 0; i < instance.exports.aloe_string_length(value); i++) text += String.fromCharCode(instance.exports.aloe_string_char(value, i));
 return text;
};
const number = value => output.push(String(value));
const instance = new WebAssembly.Instance(module, { aloe: {
 print_int: number, print_float: number, print_byte: number,
 print_bool(value) { output.push(value ? 'true' : 'false'); },
 print_char(value) { output.push(String.fromCharCode(value)); },
 print_string(value) { output.push(read(value)); }
} });
let value;
try { value = String(instance.exports.main()); }
catch (error) { if (!(error instanceof WebAssembly.RuntimeError)) throw error; value = 'trap'; }
result = { output, value, exports: Object.keys(instance.exports) };
""";

    [TestCase("print(\"\"); print(\"abc\"); print(\"日本語😀\");", TestName = "Wasm_StringLiterals")]
    [TestCase("var a=\"ab\"; var b=a+\"cd\"+\"\"; print(b); print(a); print(\"\"+\"\");", TestName = "Wasm_Concatenation")]
    [TestCase("var a=\"ab\"; print(a+\"c\"==\"abc\"); print(a==\"abc\"); print(a!=\"ax\"); print(\"\"==\"\"); print(\"AB\"==\"ab\");", TestName = "Wasm_StringEquality")]
    [TestCase("print(glue(\"a\", \"b\")); let s: string=glue(glue(\"1\",\"2\"),\"3\"); print(s);", TestName = "Wasm_StringParametersAndReturns")]
    [TestCase("const s: string=\"k\"; var t=s; t=t+s; print(t); if(t==\"kk\") { print(true); }", TestName = "Wasm_ConstAndAssignment")]
    [TestCase("var s=\"\"; var i=0; while(i<300) { s=s+\"x\"; i=i+1; } print(s);", TestName = "Wasm_ConcatenationLoop")]
    [TestCase("var v=[1,-2,2147483647]; v[1]=7; print(v[0]); print(v[1]); print(v[2]); print(v.Length);", TestName = "Wasm_IntArray")]
    [TestCase("var v=[1.5,-0.25]; v[0]=2.5; print(v[0]); print(v[1]); if(v[0] > 2) { print(v[0]+1); }", TestName = "Wasm_FloatArray")]
    [TestCase("var v=[true,false]; v[1]=true; print(v[0]); print(v[1]);", TestName = "Wasm_BoolArray")]
    [TestCase("let v: byte[]=[0,255]; v[0]=9; print(v[0]); print(v[1]); print(v[0]+v[1]);", TestName = "Wasm_ByteArray")]
    [TestCase("var v=['a','字']; v[0]='z'; print(v[0]); print(v[1]);", TestName = "Wasm_CharArray")]
    [TestCase("var v=[\"a\",\"b\"]; v[0]=v[0]+v[1]; print(v[0]); print(v[1]); foreach(s in v) { print(s); }", TestName = "Wasm_StringArray")]
    [TestCase("var v=[Mode.Off,Mode.On]; print(v[1]==Mode.On); v[0]=Mode.On; print(v[0]==Mode.On);", TestName = "Wasm_EnumArray")]
    [TestCase("let v: string[]=[]; print(v.Length); foreach(s in v) { print(s); } v=[\"n\"]; print(v[0]);", TestName = "Wasm_EmptyArray")]
    [TestCase("var sum=0; foreach(n in [1,2,3,4]) { if(n==2) { continue; } if(n==4) { break; } sum=sum+n; } print(sum);", TestName = "Wasm_ForeachControlFlow")]
    [TestCase("var v=make(5); touch(v); print(v[0]); print(make(8)[1]); print(total([3,4]));", TestName = "Wasm_ArrayParametersReturnsAndAliases")]
    [TestCase("var a=[1]; var b=a; var c=[1]; print(a==b); print(a==c); print(a!=c);", TestName = "Wasm_ArrayIdentity")]
    [TestCase("if(first([0.5]) < 1) { print(true); }", TestName = "Wasm_FloatElementInMixedComparison")]
    [TestCase("if(to_float(2) > 1) { print(to_float(2)+1); }", TestName = "Wasm_ToFloatInExpressionWithoutFloatLocals")]
    [TestCase("var a=\"1\"; var b=\"2\"; swap(a,b); print(a); print(b);", TestName = "Wasm_StringSwap")]
    [TestCase("tick(); GC.require(); GC.finish(); print(\"gc\");", TestName = "Wasm_GcBarriersWithStrings")]
    public void StringsAndArraysMatchInVmAndDirectWasm(string body)
    {
        var source = Program(body);
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var expected = new List<string>();
        vm.OutputWriter = expected.Add;
        vm.RunFromEntryPoint();
        Assert.That(vm.Pop().AsInt, Is.EqualTo(42));
        Assert.That(expected, Is.Not.Empty);
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source)));
        using var actual = RunNode(module, Host);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("42"));
        Assert.That(actual.RootElement.GetProperty("output").EnumerateArray().Select(v => v.GetString()), Is.EqualTo(expected));
    }

    [TestCase("var v=[1]; print(v[1]);")]
    [TestCase("var v=[1]; print(v[-1]);")]
    [TestCase("var v=[1]; print(v[4294967296]);")]
    [TestCase("var v=[\"a\"]; v[1]=\"b\";")]
    [TestCase("var v=[1]; v[0]=2147483648;")]
    [TestCase("var v=[1,2147483648];")]
    [TestCase("let v: float[]=[]; print(v[0]);")]
    public void InvalidArrayAccessFailsInVmAndTrapsInDirectWasm(string body)
    {
        var source = Program(body);
        Assert.Throws<VmException>(() => QuietVm(new AloeCompiler().Compile(source)).RunFromEntryPoint());
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source), Host);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
    }

    [TestCase("var v=[[1]];")]
    [TestCase("var v=[1.5:d];")]
    public void NestedAndDecimalArraysCompileForWasm(string body) // decision 0097 item 5
        => Assert.DoesNotThrow(() => new AloeWasmCompiler().Compile(new AloeCompiler().CompileForWasm(Program(body))));

    [TestCase("var v=(1,2);")]
    [TestCase("var v={1,2};")]
    public void ListsAndSetsCompileForWasm(string body) // decision 0091 (13c-2)
        => Assert.DoesNotThrow(() => new AloeWasmCompiler().Compile(new AloeCompiler().CompileForWasm(Program(body))));

    [Test]
    public void ArrayLiteralLimitIsReportedExplicitly()
    {
        var module = new AloeCompiler().CompileForWasm(Program("var v=[" + string.Join(",", Enumerable.Repeat("1", 10001)) + "];"));
        Assert.That(() => new AloeWasmCompiler().Compile(module), Throws.TypeOf<NotSupportedException>().With.Message.Contains("10000"));
    }

    [Test]
    public void FunctionsWithStringsAndArraysAndTheirAccessorsAreExported()
    {
        // Decision 0104: strings and scalar arrays cross the boundary, with the accessors of the kinds the signatures use.
        using var actual = RunNode(new AloeCompiler().CompileForWasm(Program("print(\"a\");")), Host);
        Assert.That(actual.RootElement.GetProperty("exports").EnumerateArray().Select(v => v.GetString()),
            Is.EquivalentTo(new[]
            {
                "aloe_string_length", "aloe_string_char", "aloe_string_new", "aloe_string_set_char", "aloe_array_length",
                "aloe_int_array_new", "aloe_int_array_get", "aloe_int_array_set", "aloe_float_array_new", "aloe_float_array_get",
                "aloe_float_array_set", "glue", "make", "touch", "total", "first", "main", "_start"
            }));
    }

    [Test]
    public void ScalarModulesContainNoGcTypesOrStringData()
    {
        var bytes = new AloeWasmCompiler().Compile(new AloeCompiler().CompileForWasm("function main(args: string[]): int { return 42; }"));
        Assert.That(Convert.ToHexString(bytes), Is.EqualTo(
            "0061736D01000000" + "01050160" + "00017E" + "03020100" + "07110204" + "6D61696E0000" + "065F73746172740000" + "0A07010500" + "422A0F0B"));
    }

    private static string Program(string body) => $$"""
enum Mode { Off, On }
function glue(a: string, b: string): string { return a + b; }
function make(n: int): int[] { return [n, n + 1]; }
function touch(v: int[]): void { v[0] = 99; }
function total(v: int[]): int { var sum = 0; foreach (n in v) { sum = sum + n; } return sum; }
function first(v: float[]): float { return v[0]; }
function main(args: string[]): int { {{body}} return 42; }
""";
}
