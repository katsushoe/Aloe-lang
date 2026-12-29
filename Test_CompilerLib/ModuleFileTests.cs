using Aloe.CommonLib;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0058 phase 2: namespace folders, whole-program compilation, user-namespace imports, internal,
// cyclic imports, package roots and the source root.
public sealed class ModuleFileTests
{
    [Test]
    public void ImportForms_ReachFunctionsAndClassesOfUserNamespaces()
    {
        using var project = new Project();
        project.Write("app/util/numbers.aloe", "namespace app.util;\nfunction seven(): int { return 7; }\nfunction twice(value: int): int { return value * 2; }\n");
        project.Write("app/model/box.aloe", """
namespace app.model;
class Box {
    field size: int;
    construct(size: int) { this.size = size; }
    public property Size: int { get { return this.size; } }
}
""");
        var entry = project.Write("main.aloe", """
import app.util.seven;
import app.util.twice as double;
import app.model.*;
function main(args: string[]): int {
    print(seven());
    print(double(4));
    var box = new Box(3);
    print(box.Size);
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("7\n8\n3\n"));
    }

    [Test] // decision 0127
    public void BareCalls_FindTheMethodsOfTheirTypeBeforeImportsAndTheNamespace()
    {
        using var project = new Project();
        project.Write("lib/a.aloe", """
namespace lib;
function h(): int { return 1; }
function late(): int { return 2; }
function third(): int { return 3; }
class Other {
    public method viaOther(): int { return late() + lib.late(); }
    private method late(): int { return 20; }
}
""");
        project.Write("one/a.aloe", "namespace one;\nfunction both(): int { return 3; }\n");
        project.Write("two/a.aloe", "namespace two;\nfunction both(): int { return 4; }\n");
        var entry = project.Write("main.aloe", """
import lib.h;
import lib.late;
import lib.third as g;
import lib.Other;
import one.*;
import two.*;
class Base { protected method late(): int { return 25; } }
class C extends Base {
    public method all(): void {
        print(h()); print(lib.h()); print(g()); print(late()); print(both()); print(7 |> plus);
    }
    private method h(): int { return 10; }
    private method g(): int { return 30; }
    private method both(): int { return 40; }
    private method plus(n: int): int { return n + 1; }
}
class D { public method m(): int { return h() + g() + late(); } }
function main(args: string[]): int {
    var c = new C(); c.all(); var o = new Other(); print(o.viaOther());
    var d = new D(); print(d.m());
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("10\n1\n30\n25\n40\n8\n22\n6\n"));
    }

    [Test] // decision 0129
    public void TypesOfOtherFiles_AreBasesFieldsAndParameters()
    {
        using var project = new Project();
        project.Write("one/a.aloe", """
namespace one;
import two.Base;
import main_types.Shared;
class Middle extends Base implements two.Named with Same {
    static field s: int = two.note("Middle");
    public method name(): string { return "middle"; }
    public method share(x: Shared): int { return x.n(); }
}
""");
        project.Write("one/b.aloe", "namespace one;\ntrait Same { public method same(): int { return 5; } }\n");
        project.Write("two/a.aloe", """
namespace two;
interface Named { method name(): string; }
exception Problem { field code: int; }
class Base { static field s: int = note("Base"); public virtual method v(): int { return 1; } }
function note(name: string): int { print(name); return 1; }
""");
        project.Write("main_types/a.aloe", "namespace main_types;\nclass Shared { public method n(): int { return 9; } }\n");
        var entry = project.Write("main.aloe", """
import one.Middle;
import two.Named;
import two.Problem;
import main_types.Shared;
class C extends Middle {
    static field s: int = two.note("C");
    field shared: Shared = new Shared();
    public override method v(): int { return 2; }
    public method all(): int { return this.share(this.shared) + this.same(); }
}
exception Mine : Problem { }
function show(n: Named): void { print(n.name()); }
function main(args: string[]): int {
    let c: C = new C(); print(c.v()); print(c.all()); show(c);
    try { throw Mine { Message: "m", code: 4 }; } catch (e: Problem) { print(e.code); }
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("C\nMiddle\nBase\n2\n14\nmiddle\n4\n"));
    }

    [Test]
    public void InheritanceCycleAcrossFiles_IsRejected()
    {
        using var project = new Project();
        project.Write("one/a.aloe", "namespace one;\nclass A extends two.B { }\n");
        project.Write("two/a.aloe", "namespace two;\nclass B extends one.A { }\n");
        var entry = project.Write("main.aloe", "import one.A;\nfunction main(args: string[]): int { let a: A = new A(); return 0; }\n");
        Assert.That(() => Run(entry), Throws.TypeOf<AloeCompileException>().With.Message.Contains("cannot inherit from itself"));
    }

    [Test]
    public void ImportedClassesAndTraits_AreAppliedAtCreation()
    {
        using var project = new Project();
        project.Write("app/model/user.aloe", """
namespace app.model;
trait Loud { require method label(): string; public method shout(): string { return this.label() + "!"; } }
class User {
    field name: string;
    construct(name: string) { this.name = name; }
    private method label(): string { return this.name; }
}
""");
        var entry = project.Write("main.aloe", """
import app.model.*;
function main(args: string[]): int {
    var user = new User("ann") with Loud;
    print(user.shout());
    let other: app.model.Loud = new app.model.User("bob") with app.model.Loud;
    print(other.shout());
    print(user);
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("ann!\nbob!\napp_model_User_with_app_model_Loud\n"));
    }

    [Test]
    public void TopLevelConstants_FollowTheRulesOfOtherDeclarations()
    {
        using var project = new Project();
        project.Write("app/util/limits.aloe", """
namespace app.util;
import app.model.Base;
const Limit: int = Base * 2;
internal const Hidden: int = 1;
function limit(): int { const Sum: int = Limit + Hidden; return Sum; }
""");
        project.Write("app/model/base.aloe", "namespace app.model;\nimport app.util.Limit;\nconst Base: int = 21;\nconst Next: int = Limit + 1;\n");
        var entry = project.Write("main.aloe", """
import app.util.Limit;
import app.util.Limit as Max;
import app.model.*;
const Hidden: int = 5;
function main(args: string[]): int {
    print(Limit); print(Max); print(Base); print(app.model.Next); print(Hidden); print(app.util.limit());
    let m: map<int/int> = [Limit: Base];
    print(m[42]);
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("42\n42\n21\n43\n5\n43\n21\n"));
    }

    [Test]
    public void FullyQualifiedName_LoadsTheNamespaceWithoutImport()
    {
        using var project = new Project();
        project.Write("app/util/numbers.aloe", "namespace app.util;\nfunction seven(): int { return 7; }\n");
        var entry = project.Write("main.aloe", "function main(args: string[]): int {\n    print(app.util.seven() + 1);\n    return 0;\n}\n");
        Assert.That(Run(entry), Is.EqualTo("8\n"));
    }

    [Test]
    public void FilesOfOneNamespace_SeeEachOtherWithoutImport()
    {
        using var project = new Project();
        project.Write("app/util/a.aloe", "namespace app.util;\nfunction first(): int { return second() + 1; }\n");
        project.Write("app/util/b.aloe", "namespace app.util;\nfunction second(): int { return 10; }\n");
        var entry = project.Write("main.aloe", "import app.util.first;\nfunction main(args: string[]): int {\n    print(first());\n    return 0;\n}\n");
        Assert.That(Run(entry), Is.EqualTo("11\n"));
    }

    [Test]
    public void EntryNamespace_IncludesTheOtherFilesOfItsFolder()
    {
        using var project = new Project();
        project.Write("app/extra.aloe", "namespace app;\nfunction extra(): int { return 5; }\n");
        var entry = project.Write("app/main.aloe", "namespace app;\nfunction main(args: string[]): int {\n    print(extra());\n    return 0;\n}\n");
        Assert.That(Run(entry, new AloeSourceOptions { SourceRoot = project.Root }), Is.EqualTo("5\n"));
    }

    [Test]
    public void CyclicImports_AreAllowed()
    {
        using var project = new Project();
        project.Write("app/even/even.aloe", "namespace app.even;\nimport app.odd.isOdd;\nfunction isEven(n: int): bool { if (n == 0) { return true; } return isOdd(n - 1); }\n");
        project.Write("app/odd/odd.aloe", "namespace app.odd;\nimport app.even.isEven;\nfunction isOdd(n: int): bool { if (n == 0) { return false; } return isEven(n - 1); }\n");
        var entry = project.Write("main.aloe", "import app.even.isEven;\nfunction main(args: string[]): int {\n    print(isEven(10));\n    print(isEven(7));\n    return 0;\n}\n");
        Assert.That(Run(entry), Is.EqualTo("true\nfalse\n"));
    }

    [Test]
    public void SameNameInSeveralNamespaces_StaysDistinct()
    {
        using var project = new Project();
        project.Write("app/a/a.aloe", "namespace app.a;\nfunction make(): int { return 1; }\n");
        project.Write("app/b/b.aloe", "namespace app.b;\nfunction make(): int { return 2; }\n");
        var entry = project.Write("main.aloe", """
import app.a.make as makeA;
function make(): int { return 3; }
function main(args: string[]): int {
    print(makeA());
    print(app.b.make());
    print(make());
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("1\n2\n3\n"));
    }

    [Test]
    public void DeclarationsOutsideTheEntryNamespace_UseTheQualifiedInternalName()
    {
        using var project = new Project();
        project.Write("app/errors/errors.aloe", "namespace app.errors;\nexception SaveFailed { }\nfunction fail(): void { throw SaveFailed { Message: \"denied\" }; }\n");
        var entry = project.Write("main.aloe", """
import app.errors.*;
function main(args: string[]): int {
    try { fail(); }
    catch (e: SaveFailed) { print(e.TypeName); }
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("app_errors_SaveFailed\n"));
    }

    [Test]
    public void WildcardImports_WithTheSameName_AreAmbiguous()
    {
        using var project = new Project();
        project.Write("app/a/a.aloe", "namespace app.a;\nfunction make(): int { return 1; }\n");
        project.Write("app/b/b.aloe", "namespace app.b;\nfunction make(): int { return 2; }\n");
        var entry = project.Write("main.aloe", "import app.a.*;\nimport app.b.*;\nfunction main(args: string[]): int {\n    print(make());\n    return 0;\n}\n");
        Assert.That(CompileError(entry), Does.Contain("'make' is ambiguous between wildcard imports app.a and app.b"));
    }

    [Test]
    public void LoadedButNotImportedName_DoesNotResolve()
    {
        using var project = new Project();
        project.Write("app/util/numbers.aloe", "namespace app.util;\nfunction seven(): int { return 7; }\nfunction eight(): int { return 8; }\n");
        var entry = project.Write("main.aloe", "import app.util.seven;\nfunction main(args: string[]): int {\n    print(eight());\n    return 0;\n}\n");
        Assert.That(CompileError(entry), Does.Contain("eight"));
        var mangled = project.Write("mangled.aloe", "import app.util.seven;\nfunction main(args: string[]): int {\n    print(app_util_eight());\n    return 0;\n}\n");
        Assert.That(CompileError(mangled), Does.Contain("'app_util_eight' is not declared in this namespace; write 'app.util.eight'"));
    }

    [Test]
    public void Internal_IsVisibleInsideItsPackageOnly()
    {
        using var project = new Project();
        project.Write("pkg/lib/core/core.aloe", "namespace lib.core;\ninternal function secret(): int { return 40; }\n");
        project.Write("pkg/lib/text/text.aloe", "namespace lib.text;\nimport lib.core.secret;\nfunction shown(): int { return secret() + 2; }\n");
        var options = new AloeSourceOptions { PackageRoots = [project.Path("pkg")] };

        var entry = project.Write("src/main.aloe", "import lib.text.shown;\nfunction main(args: string[]): int {\n    print(shown());\n    return 0;\n}\n");
        Assert.That(Run(entry, options), Is.EqualTo("42\n"));

        foreach (var (name, body) in new[]
        {
            ("single.aloe", "import lib.core.secret;\nfunction main(args: string[]): int {\n    print(secret());\n    return 0;\n}\n"),
            ("qualified.aloe", "function main(args: string[]): int {\n    print(lib.core.secret());\n    return 0;\n}\n"),
        })
        {
            var file = project.Write("src/" + name, body);
            Assert.That(CompileError(file, options), Does.Contain("'lib.core.secret' is internal to its package"), name);
        }
        var wildcard = project.Write("src/wildcard.aloe", "import lib.core.*;\nfunction main(args: string[]): int {\n    print(secret());\n    return 0;\n}\n");
        Assert.That(CompileError(wildcard, options), Does.Contain("secret"));
    }

    [Test]
    public void Internal_InASingleFileProgram_IsAccepted()
    {
        var module = new AloeCompiler().Compile("internal function f(): int { return 4; }\ninternal class C { }\nfunction main(args: string[]): int {\n    print(f());\n    return 0;\n}\n");
        Assert.That(RunModule(module), Is.EqualTo("4\n"));
    }

    [Test]
    public void SourceRoot_SelectsWhereNamespacesAreSearched()
    {
        using var project = new Project();
        project.Write("src/app/util/numbers.aloe", "namespace app.util;\nfunction seven(): int { return 7; }\n");
        var entry = project.Write("bin/main.aloe", "import app.util.seven;\nfunction main(args: string[]): int {\n    print(seven());\n    return 0;\n}\n");
        Assert.That(CompileError(entry), Does.Contain("Namespace 'app.util' does not exist: no folder 'app/util'"));
        Assert.That(Run(entry, new AloeSourceOptions { SourceRoot = project.Path("src") }), Is.EqualTo("7\n"));
    }

    [Test]
    public void NamespaceUnderTwoRoots_IsACompileError()
    {
        using var project = new Project();
        project.Write("app/util/a.aloe", "namespace app.util;\nfunction seven(): int { return 7; }\n");
        project.Write("pkg/app/util/b.aloe", "namespace app.util;\nfunction eight(): int { return 8; }\n");
        var entry = project.Write("main.aloe", "import app.util.seven;\nfunction main(args: string[]): int {\n    return 0;\n}\n");
        Assert.That(CompileError(entry, new AloeSourceOptions { PackageRoots = [project.Path("pkg")] }),
            Does.Contain("Namespace 'app.util' is found under more than one root"));
    }

    [TestCase("namespace app.other;\nfunction seven(): int { return 7; }\n", "is in the folder of namespace 'app.util' but declares namespace 'app.other'")]
    [TestCase("function seven(): int { return 7; }\n", "is in the folder of namespace 'app.util' but declares no namespace")]
    [TestCase("namespace app.util;\nfunction main(args: string[]): int { return 0; }\n", "Only the entry file can declare main")]
    [TestCase("namespace app.util;\nfunction seven(): int { return ; \n", "app/util/numbers.aloe, line")]
    public void InvalidNamespaceFiles_AreReportedWithTheirFile(string source, string message)
    {
        using var project = new Project();
        project.Write("app/util/numbers.aloe", source);
        var entry = project.Write("main.aloe", "import app.util.*;\nfunction main(args: string[]): int {\n    return 0;\n}\n");
        Assert.That(CompileError(entry), Does.Contain(message));
    }

    [Test]
    public void MissingNamespace_AndMissingRoots_AreCompileErrors()
    {
        using var project = new Project();
        var entry = project.Write("main.aloe", "import app.missing.thing;\nfunction main(args: string[]): int {\n    return 0;\n}\n");
        Assert.That(CompileError(entry), Does.Contain("Namespace 'app.missing' does not exist"));
        Assert.That(CompileError(entry, new AloeSourceOptions { PackageRoots = [project.Path("nowhere")] }), Does.Contain("Source root not found"));
        Assert.That(CompileError(entry, new AloeSourceOptions { PackageRoots = [project.Root] }), Does.Contain("Source root is given more than once"));
    }

    [Test]
    public void FileConstant_IsTheLogicalPathOfEachFile()
    {
        using var project = new Project();
        project.Write("app/util/where.aloe", "namespace app.util;\nfunction where(): string { return __FILE__; }\n");
        var entry = project.Write("main.aloe", "import app.util.where;\nfunction main(args: string[]): int {\n    print(where());\n    print(__FILE__);\n    return 0;\n}\n");
        Assert.That(Run(entry), Is.EqualTo("app/util/where.aloe\nmain.aloe\n"));
    }

    [Test]
    public void ClassMembers_AreNotTakenForNamesOfOtherNamespaces()
    {
        using var project = new Project();
        project.Write("app/util/numbers.aloe", "namespace app.util;\nfunction size(): int { return 99; }\n");
        var entry = project.Write("main.aloe", """
import app.util.*;
class Counter {
    field count: int;
    construct() { this.count = 3; }
    private method size(): int { return this.count; }
    public property Total: int { get { return size() + 1; } }
}
function main(args: string[]): int {
    var counter = new Counter();
    print(counter.Total);
    print(app.util.size());
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("4\n99\n"));
    }

    [Test]
    public void WasmCompilation_AcceptsMultipleFiles()
    {
        using var project = new Project();
        project.Write("app/util/numbers.aloe", "namespace app.util;\nfunction seven(): int { return 7; }\n");
        var entry = project.Write("main.aloe", "import app.util.seven;\nfunction main(args: string[]): int {\n    return seven();\n}\n");
        var module = new AloeCompiler().CompileFilesForWasm(entry);
        Assert.That(module.Functions.Select(function => function.Name), Does.Contain("app_util_seven"));
    }

    [Test]
    public void SingleFileProgram_CompilesTheSameThroughCompileFiles()
    {
        using var project = new Project();
        const string source = "enum Color { Red, Green }\nfunction main(args: string[]): int {\n    print(Color.Green == Color.Green);\n    return 0;\n}\n";
        var entry = project.Write("main.aloe", source);
        Assert.That(AloeBcCodec.Write(new AloeCompiler().CompileFiles(entry)), Is.EqualTo(AloeBcCodec.Write(new AloeCompiler().Compile(source))));
    }

    [Test]
    public void CatchName_IsABindingUnlessItIsAType()
    {
        using var project = new Project();
        project.Write("app/util/work.aloe", """
namespace app.util;
exception oops { }
function e(): int { return 1; }
function run(): void { try { print(1 / 0); } catch (e) { print(e.TypeName); } print(e()); try { throw oops { Message: "o" }; } catch (oops) { print("own"); } }
""");
        var entry = project.Write("main.aloe", """
import app.util.*;
import app.util.oops as slip;
function main(args: string[]): int {
    run();
    try { throw oops { Message: "o" }; } catch (oops) { print("wildcard"); }
    try { throw oops { Message: "o" }; } catch (slip) { print("alias"); }
    try { print(1 / 0); } catch (slip) { print("no"); } catch (e) { print(e.TypeName); }
    print(e());
    return 0;
}
""");
        Assert.That(Run(entry), Is.EqualTo("ZeroDivisionException\n1\nown\nwildcard\nalias\nZeroDivisionException\n1\n"));
    }

    private static string CompileError(string entry, AloeSourceOptions? options = null)
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().CompileFiles(entry, options))!.Message;

    private static string Run(string entry, AloeSourceOptions? options = null)
        => RunModule(AloeBcCodec.Read(new AloeCompiler().CompileFilesToAloeBc(entry, options)));

    private static string RunModule(Module module)
    {
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder(); vm.OutputWriter = line => output.AppendLine(line);
        vm.RunFromEntryPoint();
        return output.ToString().Replace("\r\n", "\n");
    }

    private sealed class Project : IDisposable
    {
        public string Root { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aloe-modules-" + Guid.NewGuid().ToString("N"));

        public Project() => Directory.CreateDirectory(Root);

        public string Path(string relative) => System.IO.Path.Combine(Root, relative);

        public string Write(string relative, string source)
        {
            var path = Path(relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, source);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
        }
    }
}
