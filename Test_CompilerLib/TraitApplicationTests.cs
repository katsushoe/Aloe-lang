using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0105: <c>new C(...) with T</c> creates an object of a class that extends C and applies the traits; the VM and direct WASM agree.</summary>
public sealed partial class WasmPrintTests
{
    private const string TraitUsers = """
trait Printable { require method toString(): string; public method printSelf(): void { print(this.toString()); } }
trait Loud { require method toString(): string; public method shout(): string { return this.toString() + "!"; } }
trait Tagged with Loud { public method tag(): string { return __TRAIT__; } }
interface HasName { property Name: string { get; } }
class User implements HasName {
    private field name: string;
    private field visits: int = 1;
    construct(name: string) { this.name = name; }
    public property Name: string { get { return this.name; } }
    private method toString(): string { return "User(" + this.name + ")"; }
    public virtual method kind(): string { return "user"; }
    public method visit(): int { this.visits = this.visits + 1; return this.visits; }
}
class Plain { public virtual method kind(): string { return "plain"; } private method toString(): string { return "Plain"; } }
class Admin extends Plain { public override method kind(): string { return "admin"; } }
class Shown with Printable, Loud { private method toString(): string { return "Shown"; } }
class Pair { private field a: User; private field n: int; construct(a: User, n: int) { this.a = a; this.n = n; } public property N: int { get { return this.n; } } public property A: User { get { return this.a; } } private method toString(): string { return "Pair"; } }
class Plain_with_Loud { construct() { } }
function shoutOf(value: Loud): string { return value.shout(); }
function nameOf(value: HasName): string { return value.Name; }
function make(name: string): Printable { return new User(name) with Printable; }

""";

    [TestCase("var p = new User(\"alice\") with Printable; p.printSelf(); print(p.Name); print(p.visit());", "User(alice)|alice|2", TestName = "TraitNew_InferredTypeHasBothMemberSets")]
    [TestCase("let u: User = new User(\"a\") with Loud; print(u.Name); print(u is Loud); print(u is Printable); let l: Loud = u as Loud; print(l.shout()); print(u == l);", "a|true|false|User(a)!|true", TestName = "TraitNew_AssignableToClassAndTrait")]
    [TestCase("var p = new User(\"b\") with (Printable, Loud); p.printSelf(); print(p.shout()); print(p);", "User(b)|User(b)!|User_with_Printable_Loud", TestName = "TraitNew_SeveralTraits")]
    [TestCase("print(shoutOf(new User(\"c\") with Loud)); print(nameOf(new User(\"d\") with Loud)); let m: Printable = make(\"e\"); m.printSelf();", "User(c)!|d|User(e)", TestName = "TraitNew_ArgumentsAndReturnValue")]
    [TestCase("let p: Pair = new Pair(new User(\"f\") with Loud, 7) with Loud; print(p.N); print(p.A is Loud); print(p is Loud);", "7|true|true", TestName = "TraitNew_NestedAndCommaBelongsToTheArguments")]
    [TestCase("var p = new Admin() with Tagged; print(p.kind()); print(p.tag()); print(p.shout()); let b: Plain = p; print(b.kind()); print(b is Admin);", "admin|Tagged|Plain!|admin|true", TestName = "TraitNew_VirtualAndIncludedTraits")]
    [TestCase("var p = new User(\"g\") with Loud; p = new User(\"h\") with Loud; print(p.shout()); let q: User = new User(\"i\"); print(q is Loud);", "User(h)!|false", TestName = "TraitNew_SameCombinationIsOneType")]
    [TestCase("let xs: Loud[] = [new User(\"j\") with Loud, new Plain() with Loud]; foreach (x in xs) { print(x.shout()); } let o: object = xs[1]; print(o is User); print(o is Plain);", "User(j)!|Plain!|false|true", TestName = "TraitNew_ArrayElements")]
    [TestCase("var i = 0; while (i < 2) { var v = new User(\"l\") with (Loud); if (v is Loud) { print(v.shout()); } i = i + 1; }", "User(l)!|User(l)!", TestName = "TraitNew_InALoop")]
    [TestCase("var a = new Plain() with Loud; var b = new Plain_with_Loud(); print(a); print(b); let p: Plain = a; print(p is Plain_with_Loud);", "Plain_with_Loud_2|Plain_with_Loud|false", TestName = "TraitNew_DeclaredClassKeepsItsName")]
    public void TraitsAppliedAtCreationMatchVm(string body, string expected)
    {
        var source = TraitUsers + "function main(args: string[]): int { " + body + " return 0; }";
        var output = new List<string>();
        var vm = QuietVm(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source))));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(string.Join("|", output), Is.EqualTo(expected).IgnoreCase);
        AssertTaskParity(source);
    }

    [Test]
    public void ReadMeAndSpecificationExamplesRun()
    {
        // Same programs as the mix-in section of ReadMe.md and the creation example of language specification 7.5.
        AssertProgram("""
trait Printable {
    require method toString(): string;
    public method printSelf(): void { print(this.toString()); }
}

class User {
    private field name: string;
    construct(name: string) { this.name = name; }
    public property Name: string { get { return this.name; } }
    private method toString(): string { return "User(" + this.name + ")"; }
}

class Guest with Printable {
    private method toString(): string { return "Guest"; }
}

function main(args: string[]): int {
    var guest = new Guest();
    guest.printSelf();                              // Guest

    var user = new User("alice") with Printable;
    user.printSelf();                               // User(alice)
    print(user.Name);                               // alice
    return 0;
}
""", "Guest", "User(alice)", "alice");
        AssertProgram("""
trait Loud {
    require method label(): string;
    public method shout(): string { return this.label() + "!"; }
}

class User {
    private field name: string;
    construct(name: string) { this.name = name; }
    private method label(): string { return this.name; }
}

function main(args: string[]): int {
    var user = new User("alice") with Loud;
    print(user.shout());
    return 0;
}
""", "alice!");
    }

    private static void AssertProgram(string source, params string[] expected)
    {
        var vm = QuietVm(new AloeCompiler().Compile(source));
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(output, Is.EqualTo(expected));
        AssertTaskParity(source);
    }

    // Direct WASM does not support with blocks on objects, so this runs in the VM only.
    [Test]
    public void TraitApplicationNextToAWithBlockRuns()
    {
        var vm = QuietVm(new AloeCompiler().Compile(TraitUsers + """
function main(args: string[]): int {
    let u: User = new User("k") with (Printable, Loud);
    with (u) { print(.Name); }
    var v = new User("m") with Loud;
    with (v) { print(.shout()); }
    return 0;
}
"""));
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(output, Is.EqualTo(new[] { "k", "User(m)!" }));
    }

    [TestCase("let u: User = new User(\"a\"); var p = u with Loud;", "when an object is created")]
    [TestCase("let u: User = new User(\"a\"); var p = u with (Loud, Printable);", "when an object is created")]
    [TestCase("var p = new User(\"a\") with Missing;", "previously declared traits")]
    [TestCase("var p = new User(\"a\") with HasName;", "implemented with 'implements'")]
    [TestCase("var p = new User(\"a\") with (Loud, Loud);", "listed more than once")]
    [TestCase("var p = new User(\"a\") with Needs;", "must provide method 'missing'")]
    [TestCase("var p = new User(\"a\") with Clash;", "conflicts with a method inherited")]
    [TestCase("var p = new User(\"a\") with (Loud, Shouter);", "conflict in class")]
    [TestCase("var p = new Closed() with Loud;", "Sealed class 'Closed' cannot be extended")]
    [TestCase("var p = new Point(1) with Loud;", "only to objects of a class")]
    [TestCase("var p = new Worker() with Loud;", "only to objects of a class")]
    [TestCase("var p = new User() with Loud;", "expects 1 arguments")]
    [TestCase("let l: Printable = new User(\"a\") with Loud;", "Type mismatch")]
    public void InvalidTraitApplicationAtCreationIsRejected(string body, string message)
    {
        var source = TraitUsers + """
trait Needs { require method missing(): int; }
trait Clash { public method visit(): int { return 0; } }
trait Shouter { public method shout(): string { return ""; } }
sealed class Closed { private method toString(): string { return ""; } }
struct Point { field x: int; construct(x: int) { this.x = x; } }
task Worker { method run(): void { this.stop(); } }

""" + "function main(args: string[]): int { " + body + " return 0; }";
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source));
        Assert.That(error!.Message, Does.Contain(message));
    }
}
