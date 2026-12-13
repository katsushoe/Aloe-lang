using Aloe.Aloe2Wasm;
using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0091 (13c-2): Lists, Sets and Maps behave the same in the VM and in direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string CollectionTypes = """
class Node { field v: int; construct(v: int) { this.v = v; } public property V: int { get { return this.v; } } }
enum Color { Red, Green, Blue }
function grow(values: int()): int() { values.Add(99); return values; }
function total(values: int()): int { var acc = 0; foreach (v in values) { acc = acc + v; } return acc; }
""";

    [TestCase("let lst: int() = (1, 2, 3); print(lst.Length); print(lst[0]); print(lst[2]);", TestName = "WasmCollection_ListLiteral")]
    [TestCase("let lst: int() = (1, 2); lst.Add(3); lst[0] = 10; lst.RemoveAt(1); print(lst.Length); foreach (v in lst) { print(v); }", TestName = "WasmCollection_ListMutation")]
    [TestCase("let lst: int() = (1, 2); var alias = lst; alias.Add(5); var other = grow(lst); print(lst.Length); print(other == lst); print(total(lst));", TestName = "WasmCollection_ListAlias")]
    [TestCase("let words: string() = (\"a\", \"b\"); words.Add(\"c\"); foreach (w in words) { print(w); } let fs: float() = (1.5, 2.5); fs.Add(3.0); print(fs[2]); let bs: bool() = (true, true); bs.Add(false); print(bs[2]); let cs: char() = ('x', 'y'); print(cs[1]);", TestName = "WasmCollection_ListKinds")]
    [TestCase("let nodes: Node() = (new Node(1), new Node(5)); nodes.Add(new Node(2)); var acc = 0; foreach (n in nodes) { acc = acc + n.V; } print(acc); let colors: Color() = (Color.Red, Color.Green); colors.Add(Color.Blue); print(colors[2] == Color.Blue);", TestName = "WasmCollection_ListReferences")]
    [TestCase("let lst: int() = (1, 2); try { print(lst[3]); } catch (e: VmException) { print(e.Message); } try { lst.RemoveAt(5); } catch (e: VmException) { print(e.Message); } try { lst[-1] = 2; } catch (e: VmException) { print(e.Message); }", TestName = "WasmCollection_ListIndexErrors")]
    [TestCase("let st: int{} = {3, 1, 3, 2}; print(st.Count); st.Add(1); st.Add(7); st.Remove(3); st.Remove(42); print(st.Contains(7)); print(st.Contains(3)); foreach (v in st) { print(v); }", TestName = "WasmCollection_SetBasics")]
    [TestCase("let a: int{} = {1, 2, 3}; let b: int{} = {4, 3, 5}; a.UnionWith(b); foreach (v in a) { print(v); } let c: int{} = {5, 1, 9, 2}; c.IntersectWith(a); foreach (v in c) { print(v); } let d: int{} = {1, 2, 3, 4}; d.ExceptWith(c); foreach (v in d) { print(v); } d.Clear(); print(d.Count);", TestName = "WasmCollection_SetAlgebra")]
    [TestCase("let words: string{} = {\"x\", \"y\"}; var alias = words; alias.Add(\"x\"); alias.Add(\"z\"); print(words.Count); print(words.Contains(\"z\")); let fs: float{} = {1.5, 1.5, 2.0}; print(fs.Count); var n = new Node(1); let nodes: Node{} = {n, n, new Node(1)}; print(nodes.Count);", TestName = "WasmCollection_SetEquality")]
    [TestCase("let mp: map<string/int> = [\"a\": 1, \"b\": 2, \"a\": 3]; print(mp.Count); print(mp[\"a\"]); mp.Set(\"c\", 4); mp.Set(\"b\", 20); mp.Remove(\"a\"); mp.Remove(\"zz\"); print(mp.ContainsKey(\"a\")); foreach (k, v in mp) { print(k); print(v); }", TestName = "WasmCollection_MapBasics")]
    [TestCase("let mp: map<int/string> = [1: \"one\", 2: \"two\"]; var alias = mp; alias.Set(3, \"three\"); foreach (k in mp) { print(k); } try { print(mp[9]); } catch (e: VmException) { print(e.Message); }", TestName = "WasmCollection_MapAliasAndMissing")]
    [TestCase("let mp: map<Color/float> = [Color.Green: 1.5]; mp.Set(Color.Red, 2.5); print(mp[Color.Red]); print(mp.ContainsKey(Color.Blue)); let byNode: map<string/Node> = [\"n\": new Node(4)]; let found: Node = byNode[\"n\"]; print(found.V);", TestName = "WasmCollection_MapKinds")]
    [TestCase("let empty: int() = (); print(empty.Length); empty.Add(2147483647); print(empty[0]); try { empty.Add(2147483648); } catch (e: VmException) { print(e.TypeName); } print(empty.Length);", TestName = "WasmCollection_IntRange")]
    [TestCase("let flags: bool{} = {true, false, true}; print(flags.Count); let chars: char{} = {'a', 'b'}; chars.Add('a'); print(chars.Count); let mp: map<int> = []; print(mp.Count); mp.Set(\"k\", 1); print(mp[\"k\"]);", TestName = "WasmCollection_SmallKindsAndEmpty")]
    public void CollectionsMatchInVmAndDirectWasm(string body)
        => AssertTaskParity(CollectionTypes + "\nfunction main(args: string[]): int { " + body + " return 0; }");

    [TestCase("class Holder { field items: int(); construct() { this.items = (1, 2); } }\nfunction main(args: string[]): int { var h = new Holder(); return 0; }", TestName = "WasmCollection_FieldUnsupported")]
    [TestCase("function main(args: string[]): int { let nested: int()() = ((1, 2), (3, 4)); print(nested.Length); return 0; }", TestName = "WasmCollection_NestedUnsupported")]
    [TestCase("function main(args: string[]): int { let lst: int() = (1, 2); print(lst); return 0; }", TestName = "WasmCollection_PrintUnsupported")]
    public void UnsupportedCollectionUsesAreRejected(string source)
        => Assert.That(() => new AloeWasmCompiler().Compile(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().CompileForWasm(source)))),
            Throws.InstanceOf<NotSupportedException>().Or.InstanceOf<AloeCompileException>());
}
