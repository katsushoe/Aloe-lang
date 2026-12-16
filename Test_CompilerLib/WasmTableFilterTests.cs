using System.Text;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0093 (W16 part 4): the standard filters that need tables or rules give the VM's results in direct WASM.</summary>
public sealed partial class WasmPipeTests
{
    /// <summary>An Aloe string literal for any text (the language has only the escapes \n \r \t \" \\).</summary>
    private static string AloeLiteral(string text)
    {
        var literal = new StringBuilder("\"");
        foreach (var c in text)
            literal.Append(c switch { '"' => "\\\"", '\\' => "\\\\", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ => c.ToString() });
        return literal.Append('"').ToString();
    }

    /// <summary>A program that writes the values through the filter stages and prints every output.</summary>
    private static string FilterProgram(string inputType, string outputType, string stages, IEnumerable<string> values)
        => $$"""
function main(args: string[]): int {
    let source: pipe<{{inputType}}> = pipe<{{inputType}}>.create();
    let result: pipe<{{outputType}}> = pipe<{{outputType}}>.create();
    source {{stages}} | result;
    {{string.Join("\n    ", values.Select(v => $"source.write({v});"))}}
    source.close();
    foreach (value in result) { print(value); }
    return 0;
}
""";

    private static IEnumerable<string> HtmlEntityInputs()
    {
        string[] fixedCases =
        {
            "&amp;&lt;&gt;&quot;&apos;&nbsp;&notin;&hearts;", "&# 65;&#+65;&#-0;&#-65;&#\t65\n;&#\v65;&#65\0;&#65 \0;&#65\0 ;",
            "&#x41;&#X41;&#x 41;&#x+41;&#x0041;&#x41\0;&#x;&#;&#", "&#xD800;&#xDFFF;&#xE000;&#xFFFF;&#x10000;&#x10FFFF;&#x110000;",
            "&#4294967295;&#4294967296;&#xFFFFFFFF;&#x100000000;&#0000000065;", "&amp &lt;; a&b;c &&amp; &AMP; &ampx; &\0lt; &l\0t; &\u016Ct;",
            "&\0\0\0\0\0\0\0lt;&\0\0\0\0\0\0\0\0lt;&thetasym;&thetasymx;", "no entities", "", "&", "&;", "\uD83D\uDE00&#128512;"
        };
        foreach (var text in fixedCases) yield return text;
        var random = new Random(20261216);
        string[] pieces = { "&", "#", "x", "X", ";", "amp", "lt", "nbsp", "theta", "sym", "0", "6", "5", "9", "F", "a", " ", "\t", "\0", "+", "-", "\uD83D\uDE00", "z" };
        for (var i = 0; i < 300; i++)
        {
            var text = new StringBuilder();
            var length = random.Next(1, 12);
            for (var p = 0; p < length; p++) text.Append(pieces[random.Next(pieces.Length)]);
            yield return text.ToString();
        }
    }

    [Test]
    public void WasmTable_HtmlEntityDecodeMatchesTheVm()
        => PipesMatchTheVm(FilterProgram("string", "string", "|: html_entity_decode", HtmlEntityInputs().Select(AloeLiteral)));

    private const string SortStructs = """
struct Row { field n: int; field b: byte; field ok: bool; field c: char; field f: float; field d: decimal; field s: string; field tag: string; }
function row(n: int, b: byte, ok: bool, c: char, f: float, d: decimal, s: string, tag: string): Row {
    return Row { n: n, b: b, ok: ok, c: c, f: f, d: d, s: s, tag: tag };
}
function main(args: string[]): int {
    let source: pipe<Row> = pipe<Row>.create();
    let result: pipe<Row> = pipe<Row>.create();
    source |: sort: KEY | result;
    source.write(row(3, to_byte(7), true, 'b', 1.5, 1.0:d, "b", "r1"));
    source.write(row(-1, to_byte(0), false, 'a', -0.5, 2.0:d, "B", "r2"));
    source.write(row(3, to_byte(255), true, 'z', 0.0, 1.00:d, "", "r3"));
    source.write(row(10, to_byte(7), false, 'b', -2.25, -3.5:d, "b", "r4"));
    source.write(row(-1, to_byte(1), true, 'A', 1.5, 1.000:d, "ab", "r5"));
    source.write(row(0, to_byte(0), false, 'b', 100.0, 0.10:d, "a", "r6"));
    source.close();
    foreach (r in result) { print(r.tag); }
    return 0;
}
""";

    public static IEnumerable<TestCaseData> SortCases()
    {
        TestCaseData Case(string name, string type, string stage, params string[] values)
            => new TestCaseData(FilterProgram(type, type, stage, values)).SetName("WasmTable_Sort" + name);
        yield return Case("Int", "int", "|: sort", "5", "-2", "5", "0", "2147483647", "-2147483648", "3");
        yield return Case("IntDesc", "int", "|: sort: desc", "5", "-2", "5", "0", "3");
        yield return Case("Empty", "int", "|: sort");
        yield return Case("String", "string", "|: sort", "\"b\"", "\"B\"", "\"\"", "\"ab\"", "\"a\"", "\"é\"", "\"b\"");
        yield return Case("StringDesc", "string", "|: sort: desc", "\"b\"", "\"B\"", "\"\"", "\"ab\"", "\"a\"");
        yield return Case("Byte", "byte", "|: sort", "to_byte(255)", "to_byte(0)", "to_byte(7)", "to_byte(7)", "to_byte(1)");
        yield return Case("ByteDesc", "byte", "|: sort: desc", "to_byte(255)", "to_byte(0)", "to_byte(7)", "to_byte(1)");
        yield return Case("Bool", "bool", "|: sort", "true", "false", "true", "false");
        yield return Case("BoolDesc", "bool", "|: sort: desc", "false", "true", "false");
        yield return Case("Char", "char", "|: sort", "'b'", "'A'", "'z'", "'a'");
        yield return Case("CharDesc", "char", "|: sort: desc", "'b'", "'A'", "'z'", "'a'");
        yield return Case("Float", "float", "|: sort", "1.5", "-0.5", "0.0", "-2.25", "1.5", "100.0");
        yield return Case("FloatDesc", "float", "|: sort: desc", "1.5", "-0.5", "0.0", "-2.25", "100.0");
        yield return Case("Decimal", "decimal", "|: sort", "1.0:d", "2.0:d", "1.00:d", "-3.5:d", "1.000:d", "0.10:d");
        yield return Case("DecimalDesc", "decimal", "|: sort: desc", "1.0:d", "2.0:d", "1.00:d", "-3.5:d", "1.000:d", "0.10:d");
        foreach (var key in new[] { "n", "b", "ok", "c", "f", "d", "s" })
        {
            yield return new TestCaseData(SortStructs.Replace("KEY", "." + key)).SetName("WasmTable_SortKey_" + key);
            yield return new TestCaseData(SortStructs.Replace("KEY", "." + key + " desc")).SetName("WasmTable_SortKeyDesc_" + key);
        }
        yield return new TestCaseData("""
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create(2);
    let middle: pipe<int> = pipe<int>.create(1);
    let result: pipe<int> = pipe<int>.create(1);
    source |: sort | middle;
    middle |: sort: desc | result;
    var i = 0;
    while (i < 9) { source.write((i * 7) % 5); i = i + 1; }
    source.close();
    foreach (value in result) { print(value); }
    return 0;
}
""").SetName("WasmTable_SortBoundedChain");
    }

    [TestCaseSource(nameof(SortCases))]
    public void SortMatchesTheVm(string source) => PipesMatchTheVm(source);

    private static string CsvEncodeProgram(IEnumerable<string[]> rows)
    {
        var writes = rows.Select((row, i) => $"let r{i}: string[] = [{string.Join(", ", row.Select(AloeLiteral))}]; source.write(r{i});");
        return $$"""
function main(args: string[]): int {
    let source: pipe<string[]> = pipe<string[]>.create();
    let result: pipe<string> = pipe<string>.create();
    source |: csvenode | result;
    {{string.Join("\n    ", writes)}}
    source.close();
    foreach (value in result) { print("[" + value + "]"); }
    return 0;
}
""";
    }

    private static string CsvDecodeProgram(IEnumerable<string> values) => $$"""
function main(args: string[]): int {
    let source: pipe<string> = pipe<string>.create();
    let result: pipe<string[]> = pipe<string[]>.create();
    source |: csvdecode | result;
    {{string.Join("\n    ", values.Select(v => $"source.write({v});"))}}
    source.close();
    foreach (row in result) {
        print(row.Length);
        var i = 0;
        while (i < row.Length) { print("[" + row[i] + "]"); i = i + 1; }
    }
    return 0;
}
""";

    private static string ParseStrProgram(IEnumerable<string> values) => $$"""
function main(args: string[]): int {
    let source: pipe<string> = pipe<string>.create();
    let result: pipe<map<string/string>> = pipe<map<string/string>>.create();
    source |: parse_str | result;
    {{string.Join("\n    ", values.Select(v => $"source.write({v});"))}}
    source.close();
    foreach (values in result) {
        print(values.Count);
        foreach (k, v in values) { print("[" + k + "]=[" + v + "]"); }
    }
    return 0;
}
""";

    private static string JsonProgram(IEnumerable<string> values) => $$"""
struct U { field id: int; field ok: bool; field name: string; }
function main(args: string[]): int {
    let source: pipe<string> = pipe<string>.create();
    let result: pipe<U> = pipe<U>.create();
    source |: json: U | result;
    {{string.Join("\n    ", values.Select(v => $"source.write({v});"))}}
    source.close();
    foreach (u in result) { print(u.id); print(u.ok); print("[" + u.name + "]"); }
    return 0;
}
""";

    private static IEnumerable<string> RandomTexts(int seed, int count, string[] pieces, int maxLength)
    {
        var random = new Random(seed);
        for (var i = 0; i < count; i++)
        {
            var text = new StringBuilder();
            var length = random.Next(0, maxLength + 1);
            for (var p = 0; p < length; p++) text.Append(pieces[random.Next(pieces.Length)]);
            yield return text.ToString();
        }
    }

    private static IEnumerable<string> CsvInputs()
        => new[] { "", "\"\"", ",", "a,", ",a", "plain,\"comma,value\",\"say \"\"hi\"\"\",\"two\r\nlines\",", "\"x\"y", "\"open", "a\"b", "a\rb" }
            .Concat(RandomTexts(161, 250, new[] { ",", "\"", "\"\"", "a", "b c", "\r", "\n", "\r\n", "\u00e9" }, 7));

    private static IEnumerable<string> ParseStrInputs()
        => new[] { "name=Aloe+Lang&city=Tokyo%20JP&utf=%E6%97%A5%E6%9C%AC&dup=first&dup=last&flag&x=a=b&&=empty", "", "&&&", "=", "a=%", "a=%4", "a=%4G", "%FF", "%C3%A9=%c3%a9", "\uD83D\uDE00=1", "\uD800" }
            .Concat(RandomTexts(162, 250, new[] { "&", "=", "a", "b", "%", "%2", "%41", "%e6%97%a5", "%E6", "%ZZ", "+", "\u00e9", "\uD83D\uDE00", "\uD800", "%C3", "%A9", "%F0%9F%98%80" }, 7));

    private static IEnumerable<string> JsonInputs()
    {
        yield return "{\"id\":2147483647,\"ok\":true,\"name\":\"\\u732B\"}";
        yield return " {\"name\":\"B\" , \"ok\":false,\"id\":-2147483648}\r\n";
        var random = new Random(163);
        string[] ids = { "1", "-0", "0", "01", "2147483648", "-2147483648", "-2147483649", "1.0", "1e2", "-", "\"1\"", "true", "12a", "007" };
        string[] oks = { "true", "false", "null", "1", "\"true\"", "tru", "falsey", "True" };
        string[] names = { "\"x\"", "\"\"", "\"\\u0041\\n\\t\\\"\\\\\\/\\b\\f\\r\"", "\"\\ud83d\\ude00\"", "\"\\ud800\"", "\"\\udc00\\ud800\"", "\"\t\"",
            "\"\\x\"", "\"\\u12G4\"", "\"\u00e9\uD83D\uDE00\"", "\"\uD800\"", "1", "\"a\" \"b\"", "\"\\u004\"" };
        string[] keys = { "\"id\"", "\"ok\"", "\"name\"", "\"\\u0069d\"", "\"other\"", "\"Id\"", "id" };
        string[] spaces = { "", "", " ", "\n", "\t", "\r", "\u00A0", "\uFEFF" };
        string Space() => spaces[random.Next(spaces.Length)];
        for (var i = 0; i < 300; i++)
        {
            var members = new List<string>
            {
                $"{Space()}\"id\"{Space()}:{Space()}{ids[random.Next(random.Next(3) == 0 ? ids.Length : 3)]}{Space()}",
                $"{Space()}\"ok\"{Space()}:{Space()}{oks[random.Next(random.Next(3) == 0 ? oks.Length : 2)]}{Space()}",
                $"{Space()}\"name\"{Space()}:{Space()}{names[random.Next(names.Length)]}{Space()}"
            };
            if (random.Next(8) == 0) members.RemoveAt(random.Next(members.Count));
            if (random.Next(8) == 0) members.Add($"{keys[random.Next(keys.Length)]}:{ids[random.Next(3)]}");
            members = members.OrderBy(_ => random.Next()).ToList();
            var body = string.Join(random.Next(15) == 0 ? ",," : ",", members);
            var text = random.Next(12) switch
            {
                0 => $"[{body}]",
                1 => $"{{{body},}}",
                2 => $"{{{body}}}x",
                3 => $"{{{body}",
                _ => $"{Space()}{{{body}}}{Space()}"
            };
            yield return text;
        }
    }

    /// <summary>Splits the inputs into those the VM accepts and those it rejects, one VM run each.</summary>
    private static (List<string> Accepted, List<string> Rejected) Classify(Func<IEnumerable<string>, string> program, IEnumerable<string> inputs)
    {
        var accepted = new List<string>();
        var rejected = new List<string>();
        foreach (var input in inputs.Distinct())
            (RunVm(program(new[] { AloeLiteral(input) })).Failure == null ? accepted : rejected).Add(input);
        return (accepted, rejected);
    }

    private void TableFilterMatchesTheVm(Func<IEnumerable<string>, string> program, IEnumerable<string> inputs, int rejectedRuns)
    {
        var (accepted, rejected) = Classify(program, inputs);
        Assert.That(accepted, Is.Not.Empty);
        PipesMatchTheVm(program(accepted.Select(AloeLiteral)));
        Assert.That(rejected, Is.Not.Empty);
        // a rejected input fails the VM run and traps in direct WASM, after the accepted values before it
        foreach (var input in rejected.Take(rejectedRuns))
            UncaughtFilterFailureFailsInVmAndTrapsInDirectWasm(program(new[] { AloeLiteral(accepted[0]), AloeLiteral(input) }));
    }

    [Test]
    public void WasmTable_CsvEncodeMatchesTheVm()
        => PipesMatchTheVm(CsvEncodeProgram(new[]
        {
            new[] { "plain", "comma,value", "say \"hi\"", "two\r\nlines", "" }, Array.Empty<string>(), new[] { "" }, new[] { "", "" },
            new[] { "\r" }, new[] { "\n", "a\"" }, new[] { "\u00e9", "x y" }
        }));

    [Test]
    public void WasmTable_CsvDecodeMatchesTheVm() => TableFilterMatchesTheVm(CsvDecodeProgram, CsvInputs(), 5);

    [Test]
    public void WasmTable_ParseStrMatchesTheVm() => TableFilterMatchesTheVm(ParseStrProgram, ParseStrInputs(), 6);

    [Test]
    public void WasmTable_JsonMatchesTheVm() => TableFilterMatchesTheVm(JsonProgram, JsonInputs(), 8);

    private static readonly decimal[] NumberFormatValues =
    {
        0m, 0.00m, 1m, -1m, 0.5m, -0.5m, 0.05m, -0.005m, 9.995m, -9.995m, 999.5m, 2.5m, -12.5m, 123456789.123456789m,
        decimal.MaxValue, decimal.MinValue, 0.0000000000000000000000000001m, 0.0050m, 100m, 1000m, 1234567.891m, 0.000123m,
        -1109264145120.5719767350605775m, 3353.9m, 99999.99999m
    };

    private static string NumberFormatProgram(IEnumerable<string> formats, IEnumerable<decimal> values)
    {
        var body = new StringBuilder();
        var index = 0;
        foreach (var format in formats)
        {
            body.Append($"    let s{index}: pipe<decimal> = pipe<decimal>.create();\n    let r{index}: pipe<string> = pipe<string>.create();\n");
            body.Append($"    s{index} |: number_format: {AloeLiteral(format)} | r{index};\n");
            foreach (var value in values)
            {
                var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                body.Append($"    s{index}.write({(text.StartsWith('-') ? "-" + text[1..] : text)}:d);\n");
            }
            body.Append($"    s{index}.close();\n    foreach (v in r{index}) {{ print(\"[\" + v + \"]\"); }}\n");
            index++;
        }
        return $"function main(args: string[]): int {{\n{body}    return 0;\n}}\n";
    }

    public static IEnumerable<TestCaseData> NumberFormatCases()
    {
        string[] fixedFormats =
        {
            "", "C", "c0", "C5", "E", "e0", "E12", "F", "f0", "F7", "G", "g0", "G1", "G3", "G29", "G40", "N", "n0", "N4", "P", "p0", "P3",
            "R", "r", "R3", "0.00", "#,##0.##", "0.###E+0", "0;(0);zero", "%0", "'a'0", "\\#0", "00.00‰", "#", " ", "N-1",
            "#,##0,,", "0.0e-00", "E+0", "e-00", "#,#", "0,0.0", "#.##;-#.##;'z'", ";;", "0;", "x;;y", "\"q;\"0", "0\\", "0'abc", "000.000E0"
        };
        var random = new Random(30);
        string[] pieces = { "0", "#", ".", ",", "%", "‰", "E+0", "e-0", "E0", "E", "'x;y'", "\"q\"", "\\#", ";", "-", " ", "a", "00", "##", ",,", "E+00" };
        var formats = fixedFormats.ToList();
        for (var i = 0; i < 100; i++)
        {
            var format = new StringBuilder();
            var length = random.Next(1, 9);
            for (var k = 0; k < length; k++) format.Append(pieces[random.Next(pieces.Length)]);
            formats.Add(format.ToString());
        }
        for (var batch = 0; batch * 25 < formats.Count; batch++)
            yield return new TestCaseData(NumberFormatProgram(formats.Skip(batch * 25).Take(25), NumberFormatValues))
                .SetName($"WasmTable_NumberFormat{batch}");
    }

    [TestCaseSource(nameof(NumberFormatCases))]
    public void NumberFormatMatchesTheVm(string source) => PipesMatchTheVm(source);

    [TestCase("D")]
    [TestCase("X4")]
    [TestCase("F1000000000")]
    [TestCase("Z")]
    public void WasmTable_NumberFormatRejectedSpecTraps(string format)
    {
        var source = NumberFormatProgram(new[] { "F1", format }, new[] { 1.25m });
        var (expected, failure) = RunVm(source);
        Assert.That(failure, Is.Not.Null);
        Assert.That(expected, Is.EqualTo(new[] { "[1.3]" }));
        UncaughtFilterFailureFailsInVmAndTrapsInDirectWasm(source);
    }

    private static string HashProgram(string filters, int length, int seed, string? capacity = null)
    {
        var random = new Random(seed);
        var body = new StringBuilder();
        body.Append($"    let s: pipe<byte> = pipe<byte>.create({capacity});\n    let r: pipe<byte> = pipe<byte>.create();\n");
        body.Append($"    s |: {filters} | r;\n");
        if (length > 64)
            body.Append($"    let i: int = 0;\n    while (i < {length}) {{ s.write(to_byte((i * 31 + {seed}) % 256)); i = i + 1; }}\n");
        else
            for (var i = 0; i < length; i++) body.Append($"    s.write(to_byte({random.Next(256)}));\n");
        body.Append("    s.close();\n    foreach (v in r) { print(v); }\n");
        return $"function main(args: string[]): int {{\n{body}    return 0;\n}}\n";
    }

    public static IEnumerable<TestCaseData> HashCases()
    {
        foreach (var filter in new[] { "sha256", "sha1", "md4", "crc32" })
        {
            foreach (var length in new[] { 0, 1, 3, 55, 56, 63, 64 })
                yield return new TestCaseData(HashProgram(filter, length, length + 7)).SetName($"WasmTable_Hash_{filter}_{length}");
            yield return new TestCaseData(HashProgram(filter, 4096 + 300, 5)).SetName($"WasmTable_Hash_{filter}_Long");
            yield return new TestCaseData(HashProgram(filter, 40, 9, "4")).SetName($"WasmTable_Hash_{filter}_Bounded");
        }
        yield return new TestCaseData(HashProgram("sha256 | filter(sha1) | filter(md4) | filter(crc32)", 20, 3)).SetName("WasmTable_Hash_Chain");
    }

    [TestCaseSource(nameof(HashCases))]
    public void HashMatchesTheVm(string source) => PipesMatchTheVm(source);
}
