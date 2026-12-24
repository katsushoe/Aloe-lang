using System.Reflection;
using System.Text.Json;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0109: the VS Code grammar in Editors/VSCode agrees with the lexer of the compiler.</summary>
public sealed class VsCodeSyntaxTests
{
    private const string Prefix = "VSCode/";
    private static readonly TextMateTokenizer Grammar = new(Resource(Prefix + "syntaxes/aloe.tmLanguage.json"));

    private static string Resource(string name)
    {
        using var stream = typeof(VsCodeSyntaxTests).Assembly.GetManifestResourceStream(name) ??
            throw new InvalidOperationException($"Missing resource '{name}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    private static IEnumerable<string> Keywords()
        => ((HashSet<string>)typeof(AloeLexer).GetField("_keywords", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!).Order();

    private static IEnumerable<string> Samples()
        => typeof(VsCodeSyntaxTests).Assembly.GetManifestResourceNames().Where(name => name.EndsWith(".aloe", StringComparison.Ordinal));

    [Test]
    public void ExtensionFilesReferToEachOther()
    {
        using var package = JsonDocument.Parse(Resource(Prefix + "package.json"));
        var contributes = package.RootElement.GetProperty("contributes");
        var language = contributes.GetProperty("languages")[0];
        var grammar = contributes.GetProperty("grammars")[0];
        using var configuration = JsonDocument.Parse(Resource(Prefix + language.GetProperty("configuration").GetString()![2..]));
        using var syntax = JsonDocument.Parse(Resource(Prefix + grammar.GetProperty("path").GetString()![2..]));
        Assert.Multiple(() =>
        {
            Assert.That(language.GetProperty("extensions")[0].GetString(), Is.EqualTo(".aloe"));
            Assert.That(grammar.GetProperty("language").GetString(), Is.EqualTo(language.GetProperty("id").GetString()));
            Assert.That(syntax.RootElement.GetProperty("scopeName").GetString(), Is.EqualTo(grammar.GetProperty("scopeName").GetString()));
            Assert.That(package.RootElement.GetProperty("main").GetString(), Is.EqualTo("./extension.js"));
            Assert.That(Resource(Prefix + "build-vsix.ps1"), Does.Contain("'extension.js'"));
            // Decision 0111: a workspace must not choose the program that is started.
            Assert.That(contributes.GetProperty("configuration").GetProperty("properties").GetProperty("aloe.compilerPath").GetProperty("scope").GetString(), Is.EqualTo("machine"));
            Assert.That(configuration.RootElement.GetProperty("comments").GetProperty("lineComment").GetString(), Is.EqualTo("//"));
        });
    }

    // A keyword added to the lexer fails here until the grammar has it.
    [TestCaseSource(nameof(Keywords))]
    public void EveryKeywordHasAColor(string keyword)
    {
        if (keyword == "main") // the lexer reserves it, but it is the name of a function
            Assert.That(ScopeOf("function main(): void", "main"), Is.EqualTo("entity.name.function.aloe"));
        else
            Assert.That(ScopeOf($"; {keyword} ;", keyword), Does.Match("^(keyword|storage|constant|variable\\.language|support\\.type)\\."));
    }

    // The compiler treats these words as keywords only in some places; elsewhere they are ordinary names.
    [TestCase("foreach (x in xs) { }", "foreach", "keyword.control.aloe")]
    [TestCase("} elseif (x) {", "elseif", "keyword.control.aloe")]
    [TestCase("let n = o as Node ifnot m;", "ifnot", "keyword.operator.word.aloe")]
    [TestCase("print(unbox o);", "unbox", "keyword.operator.word.aloe")]
    [TestCase("if (o is invalid) { }", "invalid", "constant.language.aloe")]
    [TestCase("public property N: int { get { return 1; } }", "property", "storage.type.aloe")]
    [TestCase("public property N: int { get { return 1; } }", "get", "storage.type.accessor.aloe")]
    [TestCase("property N: int { get; set; }", "set", "storage.type.accessor.aloe")]
    [TestCase("    set { this.n = value; }", "set", "storage.type.accessor.aloe")]
    [TestCase("n = set;", "set", "variable.other.readwrite.aloe")]
    [TestCase("public virtual method f(): void { }", "virtual", "storage.modifier.aloe")]
    [TestCase("public override method f(): void { }", "override", "storage.modifier.aloe")]
    [TestCase("require method f(): void;", "require", "storage.modifier.aloe")]
    [TestCase("GC.require();", "require", "entity.name.function.member.aloe")]
    [TestCase("internal class C { }", "internal", "storage.modifier.aloe")]
    [TestCase("internal = 1;", "internal", "variable.other.readwrite.aloe")]
    [TestCase("exception Bad { }", "exception", "storage.type.aloe")]
    [TestCase("exception Bad { }", "Bad", "entity.name.type.aloe")]
    [TestCase("throw Bad { Message: \"x\" };", "Message", "variable.other.property.aloe")]
    [TestCase("filter twice {", "filter", "storage.type.aloe")]
    [TestCase("a | filter(twice) | b;", "filter", "keyword.control.aloe")]
    [TestCase("a | filter(twice) | b;", "twice", "support.function.filter.aloe")]
    [TestCase("print(e.filter);", "filter", "variable.other.property.aloe")]
    [TestCase("a |: startswith: \"x\" | b;", "startswith", "support.function.filter.aloe")]
    [TestCase("a |: (. == \"x\") => drop | b;", "drop", "keyword.control.aloe")]
    [TestCase("a |: switch (.) : 1 => trim, default => drop | b;", "default", "keyword.control.aloe")]
    [TestCase("let p: pipe<int> = q;", "pipe", "support.type.collection.aloe")]
    [TestCase("let m: map<int> = q;", "map", "support.type.collection.aloe")]
    [TestCase("print(5 |> twice);", "twice", "entity.name.function.aloe")]
    [TestCase("print(ALOE_OS);", "ALOE_OS", "support.constant.aloe")]
    [TestCase("print(__LINE__);", "__LINE__", "support.constant.aloe")]
    [TestCase("let c: Color = Color.Red;", "Red", "variable.other.property.aloe")]
    [TestCase("print(\"a\\n\");", "\\n", "constant.character.escape.aloe")]
    [TestCase("print(\"a\\q\");", "\\q", "invalid.illegal.escape.aloe")]
    [TestCase("import app.util.*;", "app.util.*", "entity.name.namespace.aloe")]
    public void WordsHaveTheScopeOfTheirPlace(string source, string word, string scope)
        => Assert.That(ScopeOf(source, word), Is.EqualTo(scope));

    [TestCaseSource(nameof(Samples))]
    public void SamplesAgreeWithTheLexer(string name) => AssertAgreesWithLexer(Resource(name).TrimStart('\uFEFF'));

    [Test]
    public void LiteralsAndCommentsAgreeWithTheLexer() => AssertAgreesWithLexer("""
/* a block "comment"
   over 2 lines // */ let a: int = -5; // it's a "line" comment /*
let b: float = 1.5 - 2.25; let c: decimal = 1.50:d + 2:D; let d: int = 0xFF - 0b101 + -0x1f;
let e: char = '"'; let f: char = '\''; let g: string = "a // b /* c \" d \\"; let h: string = "日本語 'x'";
let i: int = a-1; let j: int = a/b*2%3; let k: bool = true and not false or x == null; let l: int = 1 << 3 >> 1 & 7 | 2 ^ ~a;
let m: (int) -> int = (x: int) => x + 1; let n1: map<string/int> = {}; let o = xs[0].name.Length;
""".Replace("\r\n", "\n"));

    private static string ScopeOf(string source, string word)
    {
        var start = source.LastIndexOf(word, StringComparison.Ordinal);
        var scopes = Grammar.Tokenize(source)[start..(start + word.Length)];
        Assert.That(scopes.Distinct().Count(), Is.EqualTo(1), $"'{word}' has one scope");
        return scopes[0];
    }

    private static void AssertAgreesWithLexer(string source)
    {
        var scopes = Grammar.Tokenize(source);
        var covered = new bool[source.Length];
        Assert.Multiple(() =>
        {
            foreach (var token in AloeLexer.Parse(source))
            {
                if (token.Kind == TokenKind.EndOfFile) break;
                Array.Fill(covered, true, token.Position, token.Lexeme.Length);
                // The lexer reads the sign of a literal as part of it; the grammar shows it as an operator.
                var sign = token.Lexeme.Length > 1 && token.Lexeme[0] == '-' ? 1 : 0;
                var own = scopes[(token.Position + sign)..(token.Position + token.Lexeme.Length)];
                var expected = token.Kind switch
                {
                    TokenKind.StringLiteral or TokenKind.CharLiteral => "^(string\\.quoted|constant\\.character\\.escape)\\.",
                    TokenKind.IntegerLiteral => "^constant\\.numeric\\.(integer|hex|binary)\\.",
                    TokenKind.FloatLiteral => "^constant\\.numeric\\.float\\.",
                    TokenKind.DecimalLiteral => "^constant\\.numeric\\.decimal\\.",
                    TokenKind.BoolLiteral or TokenKind.NullLiteral => "^constant\\.language\\.",
                    TokenKind.Keyword when token.Lexeme != "main" => "^(keyword|storage|variable\\.language|support\\.type)\\.",
                    _ => "^(?!string|comment|constant\\.numeric|invalid)"
                };
                Assert.That(own, Is.All.Match(expected), token.ToString());
                if (token.Kind is TokenKind.Identifier or TokenKind.Keyword)
                    Assert.That(own.Distinct().Count(), Is.EqualTo(1), $"{token} has one scope");
            }
            for (var i = 0; i < source.Length; i++)
                if (!covered[i] && !char.IsWhiteSpace(source[i]))
                    Assert.That(scopes[i], Does.StartWith("comment."), $"position {i} is in a comment");
        });
    }
}
