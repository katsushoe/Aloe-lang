using Aloe.CommonLib;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>L29: string concatenation and complete struct literals join the bounded nonthrowing try proof.</summary>
public sealed class InterfaceCompositeFlowTests
{
    [TestCase("try { var s=\"a\"+\"b\"; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { let s: string=\"a\"+(\"b\"+\"c\"); s=s+\"d\"; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var s=\"x\"; var t=s+s+\"y\"; if(t==\"xxy\") { return payload; } return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var n=Named { label: \"a\" }; var s=n.label+\"!\"+n.label; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { if((\"a\"+\"b\")==\"ab\") { return payload; } return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var s=\"a\"; while(flag) { s=s+\"b\"; break; } return payload; } catch { marker=new Plain(); }")]
    public void StringConcatenationIsNonthrowing(string body) => Safe(Source(body));

    [TestCase("try { var alias=Leaf { value: 42 }; return alias; } catch { marker=new Plain(); }")]
    [TestCase("try { let alias: Leaf=Leaf { value: 40+2 }; return alias; } catch { marker=new Plain(); }")]
    [TestCase("try { return Leaf { value: 42 }; } catch { marker=new Plain(); }")]
    [TestCase("try { return (Leaf { value: 42 }); } catch { marker=new Plain(); }")]
    [TestCase("try { var alias=Leaf { value: 1 }; alias=Leaf { value: 42 }; return alias; } catch { marker=new Plain(); }")]
    [TestCase("try { var w=Wrap { inner: Leaf { value: 42 } }; return w.inner; } catch { marker=new Plain(); }")]
    [TestCase("try { var w=Wrap { inner: payload }; var alias=w.inner; return alias; } catch { marker=new Plain(); }")]
    [TestCase("try { var m=Mixed { ok: flag and true, ch: 'a', text: \"t\"+\"u\", ratio: 1.5, kind: Kind.On, small: tiny }; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var n=Named { label: \"a\"+\"b\" }; if(n.label==\"ab\") { return payload; } return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var e=Empty { }; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var d=Defaulted { value: 42 }; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var k=Kind.On; let j: Kind=Kind.Off; return payload; } catch { marker=new Plain(); }")]
    public void CompleteStructLiteralsAreNonthrowing(string body) => Safe(Source(body));

    [TestCase("try { var alias=Leaf { value: 1/0 }; return alias; } catch { marker=new Plain(); }")]
    [TestCase("try { var alias=Leaf { value: count() }; return alias; } catch { marker=new Plain(); }")]
    [TestCase("try { var alias=Leaf { value: refs[0].value }; return alias; } catch { marker=new Plain(); }")]
    [TestCase("try { var alias=Wrap { inner: make() }; return alias.inner; } catch { marker=new Plain(); }")]
    [TestCase("try { var d=Defaulted { }; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var w=Wrap { inner: payload }; return w.Fault; } catch { marker=new Plain(); }")]
    [TestCase("try { var s=\"a\"+text(); return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var s=\"a\"+words[0]; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var s=\"a\"+(text()+\"b\"); return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var x=1; var y=x+x; return payload; } catch { marker=new Plain(); }")]
    [TestCase("try { var b=new Box(); return payload; } catch { marker=new Plain(); }")]
    public void CallsIndexingInitializersGettersAndVariableArithmeticRemainConservative(string body)
        => Conservative(Source(body));

    [TestCase("try { var alias=Leaf { value: 42, value: 1 }; return alias; } catch { }", "Duplicate struct field initializer")]
    [TestCase("try { var alias=Leaf { }; return alias; } catch { }", "initialize every field")]
    [TestCase("try { let alias: Leaf=Other { value: 1 }; return alias; } catch { }", "type mismatch")]
    [TestCase("try { var s=\"a\"+1; return payload; } catch { }", "concatenates only two string operands")]
    [TestCase("try { var alias=Leaf { value: \"x\" }; return alias; } catch { }", "")]
    public void InvalidLiteralsAndConcatenationsRemainRejected(string body, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Source(body)));
        Assert.That(error!.Message, Does.Contain(message).IgnoreCase);
    }

    private static string Source(string body) => $$"""
interface I { method emit(): void; }
class C implements I { public async method emit(): void { } }
class Plain { }
enum Kind { Off, On }
struct Leaf { field value: int; }
struct Other { field value: int; }
struct Empty { }
struct Named { field label: string; }
struct Defaulted { field value: int = 42; }
struct Mixed { field ok: bool; field ch: char; field text: string; field ratio: float; field kind: Kind; field small: byte; }
struct Wrap { field inner: Leaf; public property Fault: Leaf { get { var bad=1/0; return this.inner; } } }
class Box { public property inner: Leaf { get { var bad=1/0; return Leaf { value: 42 }; } } }
function make(): Leaf { var bad=1/0; return Leaf { value: 42 }; }
function count(): int { var bad=1/0; return 42; }
function text(): string { var bad=1/0; return "t"; }
function choose(payload: Leaf, flag: bool, tiny: byte): Leaf {
 let refs: Leaf[]=[]; let words: string[]=[]; let marker: object=new C();
 if(marker is I) { {{body}} marker.emit(); }
 return Leaf { value: 0 };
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
