namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0095: |> gives the same output in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string PipeForwardFunctions = """
function twice(x: int): int { return x * 2; }
function sub(a: int, b: int): int { return a - b; }
function seen(n: int): int { print(n); return n; }
function size(s: string): int { if (s == "hello") { return 5; } return 0; }

""";

    [TestCase("print(21 |> twice); print(10 |> sub(3)); print(3 |> twice |> sub(1) |> twice); print(1 + 2 * 3 |> twice);", TestName = "WasmPipeForward_Calls")]
    [TestCase("print(seen(1) |> sub(seen(2))); let f: (int) -> int = (x: int) => x + 100; print(5 |> f); print(\"hello\" |> size |> twice);", TestName = "WasmPipeForward_OrderValuesAndTypes")]
    public void PipeForwardMatchesInVmAndDirectWasm(string body)
        => AssertTaskParity(PipeForwardFunctions + "function main(args: string[]): int { " + body + " return 0; }");
}
