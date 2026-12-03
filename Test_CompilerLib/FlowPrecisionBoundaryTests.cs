using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>
/// Decision 0079 (L29 completion boundary): one representative per category of the bounded nonthrowing try proof.
/// A proven statement keeps interface narrowing after the try because the catch is unreachable; a conservative one
/// keeps the catch reachable, so its write discards the narrowing and the later async member call is rejected.
/// </summary>
public sealed class FlowPrecisionBoundaryTests
{
    // Proven nonthrowing categories.
    [TestCase("var x=42; var b=true; var c='a'; var f=1.5; var s=\"s\";", TestName = "Proven_ScalarLiterals")]
    [TestCase("var x=1+2*(3-1);", TestName = "Proven_IntConstantArithmeticWithoutOverflow")]
    [TestCase("var f=1.5*2.0-0.5;", TestName = "Proven_FloatConstantArithmetic")]
    [TestCase("var d=1.25:d*2:d;", TestName = "Proven_DecimalConstantArithmetic")]
    [TestCase("var t=flag; var u=tiny; var p=payload;", TestName = "Proven_LocalAndParameterReads")]
    [TestCase("var v=payload.value; var w=Wrap { inner: payload }; var n=w.inner.value;", TestName = "Proven_StructFieldReads")]
    [TestCase("var b=(1<2) and flag; if(payload.value==42) { }", TestName = "Proven_ComparisonsAndBooleanConditions")]
    [TestCase("var s=\"a\"+\"b\"; var t=s+s;", TestName = "Proven_StringConcatenation")]
    [TestCase("var l=Leaf { value: 1 }; var e=Empty { };", TestName = "Proven_CompleteStructLiterals")]
    [TestCase("var k=Kind.On;", TestName = "Proven_EnumMembers")]
    [TestCase("var x=1; x=2; let y: int=x;", TestName = "Proven_AssignmentOfProvenValues")]
    public void ProvenCategoriesKeepNarrowing(string statements) => Safe(Source(statements));

    // Permanently conservative categories.
    [TestCase("var c=count();", TestName = "Conservative_FunctionCalls")]
    [TestCase("var o=new Plain();", TestName = "Conservative_Allocation")]
    [TestCase("var w=Wrap { inner: payload }; var l=w.Fault;", TestName = "Conservative_PropertyGetters")]
    [TestCase("var r=refs[0];", TestName = "Conservative_IndexReads")]
    [TestCase("var x=1; var y=x+1;", TestName = "Conservative_VariableArithmetic")]
    [TestCase("var z=1/0;", TestName = "Conservative_ConstantArithmeticThatFails")]
    [TestCase("var n=1.5 as int ifnot 0;", TestName = "Conservative_Casts")]
    [TestCase("var s=text()+\"a\";", TestName = "Conservative_ConcatenationWithACall")]
    [TestCase("var d=Defaulted { };", TestName = "Conservative_StructLiteralWithOmittedField")]
    [TestCase("refs[0]=payload;", TestName = "Conservative_IndexWrites")]
    [TestCase("let items: pipe<int> = pipe<int>.create(); items.write(1);", TestName = "Conservative_PipeOperations")]
    public void ConservativeCategoriesDiscardNarrowing(string statements) => Conservative(Source(statements));

    private static string Source(string statements) => $$"""
interface I { method emit(): void; }
class C implements I { public async method emit(): void { } }
class Plain { }
enum Kind { Off, On }
struct Leaf { field value: int; }
struct Empty { }
struct Defaulted { field value: int = 42; }
struct Wrap { field inner: Leaf; public property Fault: Leaf { get { var bad=1/0; return this.inner; } } }
function count(): int { var bad=1/0; return 42; }
function text(): string { var bad=1/0; return "t"; }
function choose(payload: Leaf, flag: bool, tiny: byte): Leaf {
 let refs: Leaf[]=[payload];
 let marker: object=new C();
 if(marker is I) { try { {{statements}} } catch { marker=new Plain(); } marker.emit(); }
 return payload;
}
function main(args: string[]): int { let tiny: byte=7; var result=choose(Leaf { value: 42 }, true, tiny); return result.value; }
""";

    private static void Conservative(string source)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source));
        Assert.That(error!.Message, Does.Contain("Async member call requires a statically known class instance"));
    }

    private static void Safe(string source)
    {
        var settings = new AloeVmSettings(); settings.Logging.ConsoleEnabled = false; settings.Logging.FileEnabled = false;
        var vm = new AloeVm(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source))), settings);
        vm.RunFromEntryPoint(); Assert.That(vm.ValueStack.Count, Is.EqualTo(1)); Assert.That(vm.Pop().AsInt, Is.EqualTo(42));
    }
}
