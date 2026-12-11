using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0082 (W15): synchronous exceptions behave the same in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    [TestCase("try { print(1/zero()); } catch (e: ZeroDivisionException) { print(e.TypeName); print(e.Message); }", TestName = "WasmEx_ZeroDivision")]
    [TestCase("try { print(5%zero()); } catch { print(\"caught\"); }", TestName = "WasmEx_ModuloCatchAll")]
    [TestCase("try { throw Failed { Message: \"m\", code: 7 }; } catch (e: Failed) { print(e.Message); print(e.code); print(e.TypeName); }", TestName = "WasmEx_UserException")]
    [TestCase("try { throw Child { Message: \"c\" }; } catch (e: Base) { print(e.TypeName); }", TestName = "WasmEx_BaseCatchesChild")]
    [TestCase("try { throw Base { Message: \"b\" }; } catch (e: Child) { print(\"wrong\"); } catch (e: Exception) { print(e.TypeName); }", TestName = "WasmEx_ClauseOrder")]
    [TestCase("try { try { throw Failed { Message: \"in\", code: 1 }; } catch (e: Failed) { print(\"inner\"); throw; } } catch (e: Failed) { print(e.Message); }", TestName = "WasmEx_Rethrow")]
    [TestCase("try { print(1); } finally { print(2); } print(3);", TestName = "WasmEx_FinallyNormal")]
    [TestCase("try { try { print(1/zero()); } finally { print(\"f\"); } } catch { print(\"c\"); }", TestName = "WasmEx_FinallyOnException")]
    [TestCase("print(early());", TestName = "WasmEx_FinallyWithReturn")]
    [TestCase("var i=0; while(i<3) { i=i+1; try { if(i==2) { continue; } print(i); } finally { print(\"f\"); } }", TestName = "WasmEx_FinallyWithContinue")]
    [TestCase("var i=0; while(true) { try { i=i+1; if(i>1) { break; } } catch { print(\"no\"); } } print(i);", TestName = "WasmEx_BreakOutOfTry")]
    [TestCase("try { thrower(); } catch (e: Failed) { print(e.code); }", TestName = "WasmEx_AcrossFunctions")]
    [TestCase("try { print(to_byte(300)); } catch (e: Exception) { print(e.TypeName); print(e.Message); }", TestName = "WasmEx_NumericConversion")]
    [TestCase("var v=[1]; try { print(v[3]); } catch (e: Exception) { print(e.TypeName); }", TestName = "WasmEx_ArrayIndex")]
    [TestCase("var e=ExceptionInfo { Message: \"x\", TypeName: \"y\" }; print(e.Message); print(e.TypeName);", TestName = "WasmEx_ExceptionInfoLiteral")]
    public void ExceptionsMatchInVmAndDirectWasm(string body)
    {
        var source = ExceptionProgram(body);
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

    [TestCase("print(1/zero());")]
    [TestCase("throw Failed { Message: \"m\", code: 1 };")]
    [TestCase("try { print(1/zero()); } catch (e: Failed) { print(\"no\"); }")]
    public void UncaughtExceptionsFailInVmAndTrapInDirectWasm(string body)
    {
        var source = ExceptionProgram(body);
        Assert.That(() => QuietVm(new AloeCompiler().Compile(source)).RunFromEntryPoint(), Throws.Exception);
        using var actual = RunNode(new AloeCompiler().CompileForWasm(source), Host);
        Assert.That(actual.RootElement.GetProperty("value").GetString(), Is.EqualTo("trap"));
    }

    private static string ExceptionProgram(string body) => $$"""
exception Failed { field code: int; }
exception Base { }
exception Child : Base { }
function zero(): int { return 0; }
function thrower(): void { throw Failed { Message: "t", code: 9 }; }
function early(): int { try { return 1; } finally { print("cleanup"); } }
function main(args: string[]): int { {{body}} return 42; }
""";
}
