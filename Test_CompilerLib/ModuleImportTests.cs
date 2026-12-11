using Aloe.CommonLib;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0058 phase 1: namespace declaration, standard-library imports, fully qualified names, resolution order.
public sealed class ModuleImportTests
{
    private const string Main = "function main(args: string[]): int {\n";

    [Test]
    public void NamespaceDeclaration_OwnSymbolsResolveUnqualifiedAndFullyQualified()
    {
        var output = Run("namespace app.util;\nfunction helper(): int { return 7; }\n" + Main +
                         "    print(helper()); print(app.util.helper());\n    return 0;\n}\n");
        Assert.That(output, Is.EqualTo("7\n7\n"));
    }

    [TestCase("import aloe.log.LogLevel;", "LogLevel")]
    [TestCase("import aloe.log.LogLevel as Level;", "Level")]
    [TestCase("import aloe.log.*;", "LogLevel")]
    public void ImportForms_ResolveTheStandardLogLevel(string import, string name)
    {
        var output = Run(import + "\n" + Main +
            $"    var errors = {name}.Error | {name}.Fatal;\n" +
            $"    print(errors == ({name}.Fatal | {name}.Error));\n" +
            $"    print({name}.All == ({name}.Fatal | {name}.Error | {name}.Warn | {name}.Info | {name}.Debug | {name}.Trace));\n" +
            "    return 0;\n}\n");
        Assert.That(output, Is.EqualTo("true\ntrue\n"));
    }

    [Test]
    public void FullyQualifiedNames_WorkWithoutImport()
    {
        var output = Run(Main +
            "    var level = aloe.log.LogLevel.Warn;\n" +
            "    print(level == aloe.log.LogLevel.Warn);\n" +
            "    aloe.system.print(aloe.ALOE_INT_MAX);\n" +
            "    return 0;\n}\n");
        Assert.That(output, Is.EqualTo("true\n2147483647\n"));
    }

    [Test]
    public void WildcardImport_DoesNotIncludeNestedNamespaces()
    {
        var error = CompileError("import aloe.*;\n" + Main + "    var level = LogLevel.Info;\n    return 0;\n}\n");
        Assert.That(error, Does.Contain("'LogLevel' is declared in aloe.log"));
    }

    [Test]
    public void LogLevel_RequiresImportOrFullyQualifiedName()
    {
        var error = CompileError(Main + "    var level = LogLevel.Info;\n    return 0;\n}\n");
        Assert.That(error, Does.Contain("add 'import aloe.log.LogLevel;'"));
    }

    [Test]
    public void LocalVariable_ShadowsAnImportedName()
    {
        var output = Run("import aloe.log.LogLevel as Level;\n" + Main +
                         "    var Level = 3;\n    print(Level + 1);\n    return 0;\n}\n");
        Assert.That(output, Is.EqualTo("4\n"));
    }

    [Test]
    public void Parameter_ShadowsAnImportedName()
    {
        var output = Run("import aloe.log.LogLevel as Level;\nfunction twice(Level: int): int { return Level * 2; }\n" + Main +
                         "    print(twice(5));\n    return 0;\n}\n");
        Assert.That(output, Is.EqualTo("10\n"));
    }

    [Test]
    public void CurrentNamespaceDeclaration_PrecedesImportsAndFullyQualifiedNameReachesTheStandardType()
    {
        var output = Run("import aloe.log.LogLevel;\nenum LogLevel { Low, High }\n" + Main +
                         "    var mine = LogLevel.High;\n" +
                         "    var standard = aloe.log.LogLevel.Debug;\n" +
                         "    print(mine == LogLevel.High);\n" +
                         "    print(standard == aloe.log.LogLevel.Debug);\n" +
                         "    return 0;\n}\n");
        Assert.That(output, Is.EqualTo("true\ntrue\n"));
    }

    [Test]
    public void ProgramsWithoutNamespaceOrImport_AreUnchanged()
    {
        var output = Run("enum Color { Red, Green }\nclass Box { field size: int; construct() { this.size = 2; } public property Size: int { get { return this.size; } } }\n" + Main +
                         "    var box = new Box();\n    print(box.Size);\n    print(Color.Green == Color.Green);\n    return 0;\n}\n");
        Assert.That(output, Is.EqualTo("2\ntrue\n"));
    }

    [TestCase("import foo.bar.Thing;\n", "Namespace 'foo.bar' does not exist")]
    [TestCase("import aloe.log.Missing;\n", "'Missing' is not declared in namespace 'aloe.log'")]
    [TestCase("import aloe.missing.*;\n", "Namespace 'aloe.missing' does not exist")]
    [TestCase("import aloe.log.*  as All;\n", "wildcard import cannot have an alias")]
    [TestCase("import aloe.log.LogLevel as X;\nimport aloe.system.print as X;\n", "'X' is imported from both")]
    [TestCase("function f(): void { }\nimport aloe.log.LogLevel;\n", "Imports must follow the namespace declaration")]
    [TestCase("import aloe.log.LogLevel;\nnamespace app;\n", "namespace declaration must be the first declaration")]
    [TestCase("namespace app;\nnamespace other;\n", "namespace declaration must be the first declaration")]
    [TestCase("namespace aloe.mine;\n", "reserved for the standard library")]
    [TestCase("namespace App.Util;\n", "lowercase ASCII")]
    [TestCase("import aloe;\n", "An import names a namespace and a symbol")]
    public void InvalidModuleDeclarations_AreCompileErrors(string header, string message)
    {
        var error = CompileError(header + Main + "    return 0;\n}\n");
        Assert.That(error, Does.Contain(message));
    }

    [TestCase("print(aloe.log.Missing);", "'Missing' is not declared in namespace 'aloe.log'")]
    [TestCase("print(aloe.NOT_A_CONSTANT);", "'NOT_A_CONSTANT' is not declared in namespace 'aloe'")]
    public void UnknownFullyQualifiedSymbols_AreCompileErrors(string statement, string message)
    {
        var error = CompileError(Main + "    " + statement + "\n    return 0;\n}\n");
        Assert.That(error, Does.Contain(message));
    }

    [Test]
    public void FullyQualifiedImplicitName_HiddenByAFileDeclaration_IsACompileError()
    {
        var error = CompileError("function tick(): void { }\n" + Main + "    aloe.system.tick();\n    return 0;\n}\n");
        Assert.That(error, Does.Contain("is hidden by a declaration"));
    }

    private static string CompileError(string source)
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!.Message;

    private static string Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder(); vm.OutputWriter = line => output.AppendLine(line);
        vm.RunFromEntryPoint();
        return output.ToString().Replace("\r\n", "\n");
    }
}
