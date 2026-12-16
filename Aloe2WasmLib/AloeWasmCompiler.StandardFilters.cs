using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Aloe.CommonLib;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0093 (W16 part 2): the string and byte standard filters in direct WASM. A standard filter is a context like a
/// user filter; each scheduler turn runs one step of the VM's RunStringTransformFilterQuantum family (one value or one
/// output per turn), then yields like the VM's quantum loop. Case mapping, white space and Regex.Escape come from tables
/// built from the compiler's .NET runtime, so results equal the VM's; Base64 and strict UTF-8 follow the .NET rules.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    /// <summary>The standard filters direct WASM supports (decision 0093 part 2); the others are compile errors.</summary>
    private static readonly int[] WasmStandardFilters =
        { -1, -2, -3, -4, -5, -6, -7, -8, -9, -10, -11, -12, -13, -14, -15, -16, -17, -18, -19, -20, -21, -22, -23, -24, -25, -26, -27, -28, -29, -30, -31, -32, -34, -42 };

    private const int CtxArgument = 7, CtxA = 8, CtxB = 9, CtxIndex = 10, CtxState = 11, BuiltinContextLength = 12;
    private const int StJoined = 1, StEmitted = 2, StDecoded = 4;
    private const int StepContinue = 0, StepSuspend = 1, StepDone = 2;
    private const byte I32LtU = 0x49, I32GtU = 0x4B, I32LeU = 0x4D, I32GeU = 0x4F;

    private static readonly Failure BadBase64 = new("VmException", "The base64decode standard filter received invalid Base64 data.");
    private static readonly Failure BadUtf8 = new("VmException", "The utf8 standard filter received invalid UTF-8 data.");
    private static readonly Failure UrlEncodeBadText = new("VmException", "The urlencode standard filter received invalid UTF-16 text.");
    private static readonly Failure UrlDecodeBadText = new("VmException", "The urldecode standard filter received invalid UTF-16 text.");
    private static readonly Failure UrlDecodeBadEscape = new("VmException", "The urldecode standard filter received a malformed percent escape.");
    private static readonly Failure UrlDecodeBadUtf8 = new("VmException", "The urldecode standard filter decoded invalid UTF-8 data.");

    /// <summary>Simple case mappings of the runtime's invariant culture: entries of (from high, from low, to high, to low).</summary>
    private static readonly Lazy<(string Lower, string Upper)> CaseTables = new(() => (CaseTable(false), CaseTable(true)));

    /// <summary>Regex.Escape per character: entries of (character, length, replacement).</summary>
    private static readonly Lazy<string> RegexEscapeTable = new(() =>
    {
        var table = new StringBuilder();
        for (var c = 0; c < 0x10000; c++)
        {
            if (c is >= 0xD800 and <= 0xDFFF) continue;
            var text = ((char)c).ToString();
            var escaped = Regex.Escape(text);
            if (escaped != text) table.Append((char)c).Append((char)escaped.Length).Append(escaped);
        }
        return table.ToString();
    });

    private const string HtmlEscapeTable = "&\u0005&amp;<\u0004&lt;>\u0004&gt;\"\u0006&quot;'\u0005&#39;";

    /// <summary>
    /// The named character references of WebUtility.HtmlDecode (decision 0093 part 4), read from the compiler's .NET
    /// runtime: entries of (key as four 16-bit parts, character). A key packs up to eight ASCII characters, 8 bits each.
    /// </summary>
    private static readonly Lazy<string> HtmlEntityTable = new(() =>
    {
        var entities = typeof(WebUtility).GetNestedType("HtmlEntities", BindingFlags.NonPublic)
            ?.GetField("s_lookupTable", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as IDictionary<ulong, char>
            ?? throw new NotSupportedException("Direct WASM could not read the HTML entity table of this .NET runtime.");
        var table = new StringBuilder();
        foreach (var (key, character) in entities.OrderBy(entry => entry.Key))
        {
            for (var part = 3; part >= 0; part--) table.Append((char)((key >> (16 * part)) & 0xFFFF));
            table.Append(character);
        }
        return table.ToString();
    });

    /// <summary>char.IsWhiteSpace as ranges.</summary>
    private static readonly Lazy<(int From, int To)[]> WhiteSpaceRanges = new(() =>
    {
        var ranges = new List<(int, int)>();
        for (var c = 0; c < 0x10000; c++)
        {
            if (!char.IsWhiteSpace((char)c)) continue;
            if (ranges.Count > 0 && ranges[^1].Item2 == c - 1) ranges[^1] = (ranges[^1].Item1, c);
            else ranges.Add((c, c));
        }
        return ranges.ToArray();
    });

    private static string CaseTable(bool upper)
    {
        var table = new StringBuilder();
        for (var cp = 0; cp <= 0x10FFFF; cp++)
        {
            if (cp is >= 0xD800 and <= 0xDFFF) continue;
            var text = char.ConvertFromUtf32(cp);
            var mapped = upper ? text.ToUpperInvariant() : text.ToLowerInvariant();
            if (mapped == text) continue;
            if (mapped.Length != text.Length)
                throw new NotSupportedException("Direct WASM case mapping needs mappings that keep the UTF-16 length.");
            var to = char.ConvertToUtf32(mapped, 0);
            table.Append((char)(cp >> 16)).Append((char)(cp & 0xFFFF)).Append((char)(to >> 16)).Append((char)(to & 0xFFFF));
        }
        return table.ToString();
    }

    private sealed partial class Asm
    {
        public Asm AsString() { EmitGc(_s, 0x17, StringType); return this; } // ref.cast null string
        public Asm Len() { EmitGc(_s, 0x0F); return this; } // array.len
        public Asm StrGet() { EmitGc(_s, 0x0D, StringType); return this; } // array.get_u
        public Asm StrSet() { EmitGc(_s, 0x0E, StringType); return this; }
        public Asm NewStr() { EmitGc(_s, 0x07, StringType); return this; } // array.new_default
        public Asm CopyStr() { EmitGc(_s, 0x11, StringType, StringType); return this; } // array.copy
        public Asm NullStr() { _s.Write(new byte[] { 0xD0, StringType }); return this; }
        /// <summary>A string made from text in the data segment.</summary>
        public Asm Lit(ExceptionContext context, string text) => I32(context.Offset(text)).I32(text.Length).Gc(0x09, StringType, 0);
        /// <summary>The string in the global, made once from the text.</summary>
        public Asm Table(ExceptionContext context, int global, string text)
            => GGet(global).Op(RefIsNull).If(a => a.Lit(context, text).GSet(global)).GGet(global);
        /// <summary>record[field] = value, with the record in the local.</summary>
        public Asm Put(int local, int field, Action<Asm> value) { Get(local).I32(field); value(this); return ArraySet(); }
    }

    /// <summary>Adds the standard filter helpers of the filters the module binds (decision 0093 part 2).</summary>
    private static void AddStandardFilterHelpers(ExceptionContext context, PipeContext p, Func<int[], int?, Action<Asm>, int[], int> add)
    {
        if (p.Builtins.Count == 0) return;
        var used = p.Builtins;
        var rec = NullableReference(RecordType);
        var str = NullableReference(StringType);
        var objects = context.Objects!;
        int Add(int[] parameters, int? result, Action<Asm> body, params int[] locals) => add(parameters, result, body, locals);
        bool needCase = used.Any(i => i is -1 or -2 or -11 or -12 or -13);
        var lowerTable = objects.AddGlobal(str, 0);
        var upperTable = objects.AddGlobal(str, 0);
        var regexTable = objects.AddGlobal(str, 0);
        var htmlTable = objects.AddGlobal(str, 0);
        var entityTable = objects.AddGlobal(str, 0);

        // ---- strings and builders: a builder is a record [buffer, length] ----
        var subStr = Add(new[] { str, I32, I32 }, str, a => a
            .Get(2).Get(1).Op(I32Sub).NewStr().Tee(3).I32(0).Get(0).Get(1).Get(2).Get(1).Op(I32Sub).CopyStr().Get(3), str);
        var bNew = Add(Array.Empty<int>(), rec, a => a.I32(16).NewStr().I32(0).Int31().Gc(0x08, RecordType, 2));
        // BReserve(b, extra): buffer 2, length 3, capacity 4, new buffer 5
        var bReserve = Add(new[] { rec, I32 }, null, a => a
            .Get(0).Item(0).AsString().Tee(2).Len().Set(4)
            .Get(0).Item(1).AsInt31().Set(3)
            .Get(3).Get(1).Op(I32Add).Get(4).Op(I32GtS).If(b => b
                .Get(4).I32(2).Op(I32Mul).Tee(4).Get(3).Get(1).Op(I32Add).Op(I32LtS).If(c => c.Get(3).Get(1).Op(I32Add).Set(4))
                .Get(4).NewStr().Tee(5).I32(0).Get(2).I32(0).Get(3).CopyStr()
                .Put(0, 0, c => c.Get(5))),
            str, I32, I32, str);
        var bChar = Add(new[] { rec, I32 }, null, a => a
            .Get(0).I32(1).H(bReserve)
            .Get(0).Item(1).AsInt31().Set(2)
            .Get(0).Item(0).AsString().Get(2).Get(1).StrSet()
            .Put(0, 1, b => b.Get(2).I32(1).Op(I32Add).Int31()),
            I32);
        var bRange = Add(new[] { rec, str, I32, I32 }, null, a => a
            .Get(0).Get(3).Get(2).Op(I32Sub).H(bReserve)
            .Get(0).Item(1).AsInt31().Set(4)
            .Get(0).Item(0).AsString().Get(4).Get(1).Get(2).Get(3).Get(2).Op(I32Sub).CopyStr()
            .Put(0, 1, b => b.Get(4).Get(3).Get(2).Op(I32Sub).Op(I32Add).Int31()),
            I32);
        var bStr = Add(new[] { rec, str }, null, a => a.Get(0).Get(1).I32(0).Get(1).Len().H(bRange));
        var bString = Add(new[] { rec }, str, a => a.Get(0).Item(0).AsString().I32(0).Get(0).Item(1).AsInt31().H(subStr));
        var bClear = Add(new[] { rec }, null, a => a.Put(0, 1, b => b.I32(0).Int31()));

        // ---- characters ----
        var isWs = Add(new[] { I32 }, I32, a =>
        {
            a.I32(0);
            foreach (var (from, to) in WhiteSpaceRanges.Value) a.Get(0).I32(from).Op(I32Sub).I32(to - from).Op(I32LeU).Op(I32Or);
        });
        // CaseCp(cp, table): binary search. lo 2, hi 3, mid 4, from 5
        var caseCp = Add(new[] { I32, str }, I32, a => a
            .Get(1).Len().I32(2).Op(I32ShrU).I32(1).Op(I32Sub).Set(3)
            .Loop(b => b
                .Get(2).Get(3).Op(I32GtS).BrIf(1)
                .Get(2).Get(3).Op(I32Add).I32(1).Op(I32ShrS).Set(4)
                .Get(1).Get(4).I32(2).Op(I32Shl).StrGet().I32(16).Op(I32Shl)
                .Get(1).Get(4).I32(2).Op(I32Shl).I32(1).Op(I32Add).StrGet().Op(I32Or).Tee(5)
                .Get(0).Op(I32Eq).If(c => c
                    .Get(1).Get(4).I32(2).Op(I32Shl).I32(2).Op(I32Add).StrGet().I32(16).Op(I32Shl)
                    .Get(1).Get(4).I32(2).Op(I32Shl).I32(3).Op(I32Add).StrGet().Op(I32Or).Return())
                .Get(5).Get(0).Op(I32LtS).IfElse(c => c.Get(4).I32(1).Op(I32Add).Set(2), c => c.Get(4).I32(1).Op(I32Sub).Set(3))
                .Br(0))
            .Get(0),
            I32, I32, I32, I32);
        var lower = Add(new[] { I32 }, I32, a =>
        {
            a.Get(0);
            if (needCase) a.Table(context, lowerTable, CaseTables.Value.Lower).H(caseCp);
        });
        var upper = Add(new[] { I32 }, I32, a =>
        {
            a.Get(0);
            if (needCase) a.Table(context, upperTable, CaseTables.Value.Upper).H(caseCp);
        });
        // CaseMap(s, upper): b 2, i 3, n 4, c 5, cp 6
        var caseMap = Add(new[] { str, I32 }, str, a => a
            .H(bNew).Set(2).Get(0).Len().Set(4)
            .Loop(b => b
                .Get(3).Get(4).Op(I32GeS).BrIf(1)
                .Get(0).Get(3).StrGet().Set(5)
                .Get(5).I32(0xFC00).Op(I32And).I32(0xD800).Op(I32Eq).Get(3).I32(1).Op(I32Add).Get(4).Op(I32LtS).Op(I32And)
                .IfValue(I32, c => c.Get(0).Get(3).I32(1).Op(I32Add).StrGet().I32(0xFC00).Op(I32And).I32(0xDC00).Op(I32Eq), c => c.I32(0))
                .IfElse(c => c
                    .Get(5).I32(0xD800).Op(I32Sub).I32(10).Op(I32Shl)
                    .Get(0).Get(3).I32(1).Op(I32Add).StrGet().I32(0xDC00).Op(I32Sub).Op(I32Or).I32(0x10000).Op(I32Add).Set(6)
                    .Get(1).IfValue(I32, d => d.Get(6).H(upper), d => d.Get(6).H(lower)).Set(6)
                    .Get(2).Get(6).I32(0x10000).Op(I32Sub).I32(10).Op(I32ShrU).I32(0xD800).Op(I32Add).H(bChar)
                    .Get(2).Get(6).I32(0x3FF).Op(I32And).I32(0xDC00).Op(I32Add).H(bChar)
                    .Get(3).I32(2).Op(I32Add).Set(3),
                  c => c
                    .Get(5).I32(0xF800).Op(I32And).I32(0xD800).Op(I32Eq).IfElse(d => d.Get(2).Get(5).H(bChar),
                        d => d.Get(2).Get(1).IfValue(I32, e => e.Get(5).H(upper), e => e.Get(5).H(lower)).H(bChar))
                    .Get(3).I32(1).Op(I32Add).Set(3))
                .Br(0))
            .Get(2).H(bString),
            rec, I32, I32, I32, I32);
        // Trim(s, mode): 1 start, 2 end. start 2, end 3
        var trim = Add(new[] { str, I32 }, str, a => a
            .Get(0).Len().Set(3)
            .Get(1).I32(1).Op(I32And).If(b => b.Loop(c => c
                .Get(2).Get(3).Op(I32GeS).BrIf(1)
                .Get(0).Get(2).StrGet().H(isWs).Op(I32Eqz).BrIf(1)
                .Get(2).I32(1).Op(I32Add).Set(2).Br(0)))
            .Get(1).I32(2).Op(I32And).If(b => b.Loop(c => c
                .Get(3).Get(2).Op(I32LeS).BrIf(1)
                .Get(0).Get(3).I32(1).Op(I32Sub).StrGet().H(isWs).Op(I32Eqz).BrIf(1)
                .Get(3).I32(1).Op(I32Sub).Set(3).Br(0)))
            .Get(0).Get(2).Get(3).H(subStr),
            I32, I32);
        // CaseStyle(s, index): camelcase -11, pascalcase -12, snakecase -13. out 2, i 3, n 4, start 5, count 6, word 7, c 8
        var caseStyle = Add(new[] { str, I32 }, str, a => a
            .H(bNew).Set(2).Get(0).Len().Set(4)
            .Loop(b => b
                .Loop(c => c.Get(3).Get(4).Op(I32GeS).BrIf(1).Get(0).Get(3).StrGet().H(isWs).Op(I32Eqz).BrIf(1).Get(3).I32(1).Op(I32Add).Set(3).Br(0))
                .Get(3).Get(4).Op(I32GeS).BrIf(1)
                .Get(3).Set(5)
                .Loop(c => c.Get(3).Get(4).Op(I32GeS).BrIf(1).Get(0).Get(3).StrGet().H(isWs).BrIf(1).Get(3).I32(1).Op(I32Add).Set(3).Br(0))
                .Get(0).Get(5).Get(3).H(subStr).I32(0).H(caseMap).Set(7)
                .Get(1).I32(-13).Op(I32Eq).IfElse(c => c
                    .Get(6).If(d => d.Get(2).I32('_').H(bChar))
                    .Get(2).Get(7).H(bStr),
                  c => c.Get(1).I32(-11).Op(I32Eq).Get(6).Op(I32Eqz).Op(I32And).IfElse(d => d.Get(2).Get(7).H(bStr), d => d
                    .Get(7).I32(0).StrGet().Set(8)
                    .Get(2).Get(8).I32(0xF800).Op(I32And).I32(0xD800).Op(I32Eq).IfValue(I32, e => e.Get(8), e => e.Get(8).H(upper)).H(bChar)
                    .Get(2).Get(7).I32(1).Get(7).Len().H(bRange)))
                .Get(6).I32(1).Op(I32Add).Set(6)
                .Br(0))
            .Get(2).H(bString),
            rec, I32, I32, I32, I32, str, I32);
        // ReplaceChars(s, table): b 2, i 3, n 4, c 5, j 6, table length 7
        var replaceChars = Add(new[] { str, str }, str, a => a
            .H(bNew).Set(2).Get(0).Len().Set(4).Get(1).Len().Set(7)
            .For(3, 0, b => b.Get(4), b => b
                .Get(0).Get(3).StrGet().Set(5)
                .I32(0).Set(6)
                .Loop(c => c
                    .Get(6).Get(7).Op(I32GeS).If(d => d.Get(2).Get(5).H(bChar)).Get(6).Get(7).Op(I32GeS).BrIf(1)
                    .Get(1).Get(6).StrGet().Get(5).Op(I32Eq).If(d => d
                        .Get(2).Get(1).Get(6).I32(2).Op(I32Add).Get(6).I32(2).Op(I32Add).Get(1).Get(6).I32(1).Op(I32Add).StrGet().Op(I32Add).H(bRange)
                        .Br(2))
                    .Get(6).I32(2).Op(I32Add).Get(1).Get(6).I32(1).Op(I32Add).StrGet().Op(I32Add).Set(6)
                    .Br(0)))
            .Get(2).H(bString),
            rec, I32, I32, I32, I32, I32);
        // MatchAt(s, sub, at): k 3, m 4
        var matchAt = Add(new[] { str, str, I32 }, I32, a => a
            .Get(1).Len().Set(4)
            .Get(2).Get(4).Op(I32Add).Get(0).Len().Op(I32GtS).If(b => b.I32(0).Return())
            .For(3, 0, b => b.Get(4), b => b
                .Get(0).Get(2).Get(3).Op(I32Add).StrGet().Get(1).Get(3).StrGet().Op(I32Ne).If(c => c.I32(0).Return()))
            .I32(1),
            I32, I32);
        // IndexOfFrom(s, sub, from): ordinal. i 3
        var indexOf = Add(new[] { str, str, I32 }, I32, a => a
            .Get(2).Set(3)
            .Loop(b => b
                .Get(3).Get(1).Len().Op(I32Add).Get(0).Len().Op(I32GtS).BrIf(1)
                .Get(0).Get(1).Get(3).H(matchAt).If(c => c.Get(3).Return())
                .Get(3).I32(1).Op(I32Add).Set(3).Br(0))
            .I32(-1),
            I32);
        // ReplaceAll(s, from, to): ordinal, left to right. b 3, i 4, n 5, from length 6
        var replaceAll = Add(new[] { str, str, str }, str, a => a
            .H(bNew).Set(3).Get(0).Len().Set(5).Get(1).Len().Set(6)
            .Loop(b => b
                .Get(4).Get(5).Op(I32GeS).BrIf(1)
                .Get(0).Get(1).Get(4).H(matchAt).If(c => c.Get(3).Get(2).H(bStr).Get(4).Get(6).Op(I32Add).Set(4).Br(1))
                .Get(3).Get(0).Get(4).StrGet().H(bChar).Get(4).I32(1).Op(I32Add).Set(4).Br(0))
            .Get(3).H(bString),
            rec, I32, I32, I32);

        // ---- strip_tags ----
        var nameStart = Add(new[] { I32 }, I32, a => a.Get(0).I32(0x20).Op(I32Or).I32('a').Op(I32Sub).I32(25).Op(I32LeU));
        var namePart = Add(new[] { I32 }, I32, a => a
            .Get(0).H(nameStart).Get(0).I32('0').Op(I32Sub).I32(9).Op(I32LeU).Op(I32Or)
            .Get(0).I32('-').Op(I32Eq).Op(I32Or).Get(0).I32('_').Op(I32Eq).Op(I32Or)
            .Get(0).I32(':').Op(I32Eq).Op(I32Or).Get(0).I32('.').Op(I32Eq).Op(I32Or));
        // Delim(s, pos): the next '>' outside quotes, or -1. quote 2, current 3
        var delim = Add(new[] { str, I32 }, I32, a => a
            .Loop(b => b
                .Get(1).Get(0).Len().Op(I32GeS).BrIf(1)
                .Get(0).Get(1).StrGet().Set(3)
                .Get(2).IfElse(c => c.Get(3).Get(2).Op(I32Eq).If(d => d.I32(0).Set(2)),
                    c => c.Get(3).I32('\'').Op(I32Eq).Get(3).I32('"').Op(I32Eq).Op(I32Or).IfElse(d => d.Get(3).Set(2),
                        d => d.Get(3).I32('>').Op(I32Eq).If(e => e.Get(1).Return())))
                .Get(1).I32(1).Op(I32Add).Set(1).Br(0))
            .I32(-1),
            I32, I32);
        // MarkupEnd(s, start): TryFindHtmlMarkupEnd. pos 2, n 3, c 4, index 5
        var markupEnd = Add(new[] { str, I32 }, I32, a => a
            .Get(0).Len().Set(3)
            .Get(0).Lit(context, "<!--").Get(1).H(matchAt).If(b => b
                .Get(0).Lit(context, "-->").Get(1).I32(4).Op(I32Add).H(indexOf).Tee(5).I32(0).Op(I32LtS).If(c => c.I32(-1).Return())
                .Get(5).I32(2).Op(I32Add).Return())
            .Get(1).I32(1).Op(I32Add).Tee(2).Get(3).Op(I32GeS).If(b => b.I32(-1).Return())
            .Get(0).Get(2).StrGet().Set(4)
            .Get(4).I32('/').Op(I32Eq).IfElse(b => b.Get(2).I32(1).Op(I32Add).Set(2), b => b
                .Get(4).I32('!').Op(I32Eq).Get(4).I32('?').Op(I32Eq).Op(I32Or).IfElse(c => c
                    .Get(2).I32(1).Op(I32Add).Tee(2).Get(3).Op(I32GeS).If(d => d.I32(-1).Return())
                    .Get(0).Get(2).StrGet().Tee(4).H(isWs).Get(4).I32('>').Op(I32Eq).Op(I32Or).If(d => d.I32(-1).Return())
                    .Get(0).Get(2).H(delim).Return(),
                  c => c.Get(4).H(nameStart).Op(I32Eqz).If(d => d.I32(-1).Return())))
            .Get(2).Get(3).Op(I32GeS).If(b => b.I32(-1).Return())
            .Get(0).Get(2).StrGet().H(nameStart).Op(I32Eqz).If(b => b.I32(-1).Return())
            .Get(2).I32(1).Op(I32Add).Set(2)
            .Loop(b => b.Get(2).Get(3).Op(I32GeS).BrIf(1).Get(0).Get(2).StrGet().H(namePart).Op(I32Eqz).BrIf(1).Get(2).I32(1).Op(I32Add).Set(2).Br(0))
            .Get(2).Get(3).Op(I32LtS).If(b => b
                .Get(0).Get(2).StrGet().Tee(4).H(isWs).Op(I32Eqz)
                .Get(4).I32('/').Op(I32Ne).Op(I32And).Get(4).I32('>').Op(I32Ne).Op(I32And).If(c => c.I32(-1).Return()))
            .Get(0).Get(2).H(delim),
            I32, I32, I32, I32);
        // StripTags(s): b 1, pos 2, n 3, end 4
        var stripTags = Add(new[] { str }, str, a => a
            .H(bNew).Set(1).Get(0).Len().Set(3)
            .Loop(b => b
                .Get(2).Get(3).Op(I32GeS).BrIf(1)
                .Get(0).Get(2).StrGet().I32('<').Op(I32Eq).IfValue(I32, c => c.Get(0).Get(2).H(markupEnd), c => c.I32(-1)).Tee(4)
                .I32(0).Op(I32LtS).IfElse(c => c.Get(1).Get(0).Get(2).StrGet().H(bChar), c => c.Get(4).Set(2))
                .Get(2).I32(1).Op(I32Add).Set(2).Br(0))
            .Get(1).H(bString),
            rec, I32, I32, I32);

        // ---- UTF-8, hex and Base64: bytes are strings of code units 0..255 ----
        // Utf8Encode(s): strict, null for an unpaired surrogate. b 1, i 2, n 3, c 4, cp 5
        var utf8Encode = Add(new[] { str }, str, a => a
            .H(bNew).Set(1).Get(0).Len().Set(3)
            .Loop(b => b
                .Get(2).Get(3).Op(I32GeS).BrIf(1)
                .Get(0).Get(2).StrGet().Set(4)
                .Get(4).I32(0x80).Op(I32LtU).IfElse(c => c.Get(1).Get(4).H(bChar), c => c
                    .Get(4).I32(0x800).Op(I32LtU).IfElse(d => d
                        .Get(1).Get(4).I32(6).Op(I32ShrU).I32(0xC0).Op(I32Or).H(bChar)
                        .Get(1).Get(4).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(bChar),
                      d => d.Get(4).I32(0xF800).Op(I32And).I32(0xD800).Op(I32Eq).IfElse(e => e
                        .Get(4).I32(0xDC00).Op(I32GeU).Get(2).I32(1).Op(I32Add).Get(3).Op(I32GeS).Op(I32Or).If(f => f.NullStr().Return())
                        .Get(0).Get(2).I32(1).Op(I32Add).StrGet().I32(0xFC00).Op(I32And).I32(0xDC00).Op(I32Ne).If(f => f.NullStr().Return())
                        .Get(4).I32(0xD800).Op(I32Sub).I32(10).Op(I32Shl)
                        .Get(0).Get(2).I32(1).Op(I32Add).StrGet().I32(0xDC00).Op(I32Sub).Op(I32Or).I32(0x10000).Op(I32Add).Set(5)
                        .Get(1).Get(5).I32(18).Op(I32ShrU).I32(0xF0).Op(I32Or).H(bChar)
                        .Get(1).Get(5).I32(12).Op(I32ShrU).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(bChar)
                        .Get(1).Get(5).I32(6).Op(I32ShrU).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(bChar)
                        .Get(1).Get(5).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(bChar)
                        .Get(2).I32(1).Op(I32Add).Set(2),
                      e => e
                        .Get(1).Get(4).I32(12).Op(I32ShrU).I32(0xE0).Op(I32Or).H(bChar)
                        .Get(1).Get(4).I32(6).Op(I32ShrU).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(bChar)
                        .Get(1).Get(4).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(bChar))))
                .Get(2).I32(1).Op(I32Add).Set(2).Br(0))
            .Get(1).H(bString),
            rec, I32, I32, I32, I32);
        // Utf8Decode(bytes): strict like UTF8Encoding(false, true), null when invalid.
        // b 1, i 2, n 3, c 4, need 5, cp 6, min 7, k 8, d 9
        var utf8Decode = Add(new[] { str }, str, a => a
            .H(bNew).Set(1).Get(0).Len().Set(3)
            .Loop(b => b
                .Get(2).Get(3).Op(I32GeS).BrIf(1)
                .Get(0).Get(2).StrGet().Set(4)
                .Get(4).I32(0x80).Op(I32LtU).If(c => c.Get(1).Get(4).H(bChar).Get(2).I32(1).Op(I32Add).Set(2).Br(1))
                .Get(4).I32(0xC2).Op(I32Sub).I32(0xDF - 0xC2).Op(I32LeU).IfElse(
                    c => c.I32(1).Set(5).Get(4).I32(0x1F).Op(I32And).Set(6).I32(0x80).Set(7),
                    c => c.Get(4).I32(0xE0).Op(I32Sub).I32(0x0F).Op(I32LeU).IfElse(
                        d => d.I32(2).Set(5).Get(4).I32(0x0F).Op(I32And).Set(6).I32(0x800).Set(7),
                        d => d.Get(4).I32(0xF0).Op(I32Sub).I32(4).Op(I32LeU).IfElse(
                            e => e.I32(3).Set(5).Get(4).I32(7).Op(I32And).Set(6).I32(0x10000).Set(7),
                            e => e.NullStr().Return())))
                .Get(2).Get(5).Op(I32Add).Get(3).Op(I32GeS).If(c => c.NullStr().Return())
                .For(8, 1, c => c.Get(5).I32(1).Op(I32Add), c => c
                    .Get(0).Get(2).Get(8).Op(I32Add).StrGet().Tee(9).I32(0xC0).Op(I32And).I32(0x80).Op(I32Ne).If(d => d.NullStr().Return())
                    .Get(6).I32(6).Op(I32Shl).Get(9).I32(0x3F).Op(I32And).Op(I32Or).Set(6))
                .Get(6).Get(7).Op(I32LtU).Get(6).I32(0x10FFFF).Op(I32GtU).Op(I32Or)
                .Get(6).I32(0xD800).Op(I32Sub).I32(0x7FF).Op(I32LeU).Op(I32Or).If(c => c.NullStr().Return())
                .Get(6).I32(0x10000).Op(I32LtU).IfElse(c => c.Get(1).Get(6).H(bChar), c => c
                    .Get(1).Get(6).I32(0x10000).Op(I32Sub).I32(10).Op(I32ShrU).I32(0xD800).Op(I32Add).H(bChar)
                    .Get(1).Get(6).I32(0x3FF).Op(I32And).I32(0xDC00).Op(I32Add).H(bChar))
                .Get(2).Get(5).Op(I32Add).I32(1).Op(I32Add).Set(2).Br(0))
            .Get(1).H(bString),
            rec, I32, I32, I32, I32, I32, I32, I32, I32);
        var hexChar = Add(new[] { I32 }, I32, a => a
            .Get(0).I32(10).Op(I32LtU).IfValue(I32, b => b.Get(0).I32('0').Op(I32Add), b => b.Get(0).I32('A' - 10).Op(I32Add)));
        var hexValue = Add(new[] { I32 }, I32, a => a
            .Get(0).I32('0').Op(I32Sub).I32(9).Op(I32LeU).If(b => b.Get(0).I32('0').Op(I32Sub).Return())
            .Get(0).I32('A').Op(I32Sub).I32(5).Op(I32LeU).If(b => b.Get(0).I32('A' - 10).Op(I32Sub).Return())
            .Get(0).I32('a').Op(I32Sub).I32(5).Op(I32LeU).If(b => b.Get(0).I32('a' - 10).Op(I32Sub).Return())
            .I32(-1));
        var unreserved = Add(new[] { I32 }, I32, a => a
            .Get(0).H(nameStart).Get(0).I32('0').Op(I32Sub).I32(9).Op(I32LeU).Op(I32Or)
            .Get(0).I32('-').Op(I32Eq).Op(I32Or).Get(0).I32('.').Op(I32Eq).Op(I32Or)
            .Get(0).I32('_').Op(I32Eq).Op(I32Or).Get(0).I32('~').Op(I32Eq).Op(I32Or));
        // UrlEncode(s): bytes 1, b 2, i 3, c 4
        var urlEncode = Add(new[] { str }, str, a => a
            .Get(0).H(utf8Encode).Tee(1).Op(RefIsNull).If(b => b.Fail(UrlEncodeBadText))
            .H(bNew).Set(2)
            .For(3, 0, b => b.Get(1).Len(), b => b
                .Get(1).Get(3).StrGet().Set(4)
                .Get(4).H(unreserved).IfElse(c => c.Get(2).Get(4).H(bChar), c => c
                    .Get(2).I32('%').H(bChar)
                    .Get(2).Get(4).I32(4).Op(I32ShrU).H(hexChar).H(bChar)
                    .Get(2).Get(4).I32(15).Op(I32And).H(hexChar).H(bChar)))
            .Get(2).H(bString),
            str, rec, I32, I32);
        // UrlDecode(s): bytes 1, b 2, i 3, n 4, high 5, low 6, result 7
        var urlDecode = Add(new[] { str }, str, a => a
            .Get(0).H(utf8Encode).Tee(1).Op(RefIsNull).If(b => b.Fail(UrlDecodeBadText))
            .H(bNew).Set(2).Get(1).Len().Set(4)
            .Loop(b => b
                .Get(3).Get(4).Op(I32GeS).BrIf(1)
                .Get(1).Get(3).StrGet().I32('%').Op(I32Ne).If(c => c.Get(2).Get(1).Get(3).StrGet().H(bChar).Get(3).I32(1).Op(I32Add).Set(3).Br(1))
                .Get(3).I32(2).Op(I32Add).Get(4).Op(I32GeS).If(c => c.Fail(UrlDecodeBadEscape))
                .Get(1).Get(3).I32(1).Op(I32Add).StrGet().H(hexValue).Tee(5).I32(0).Op(I32LtS)
                .Get(1).Get(3).I32(2).Op(I32Add).StrGet().H(hexValue).Tee(6).I32(0).Op(I32LtS).Op(I32Or).If(c => c.Fail(UrlDecodeBadEscape))
                .Get(2).Get(5).I32(4).Op(I32Shl).Get(6).Op(I32Or).H(bChar)
                .Get(3).I32(3).Op(I32Add).Set(3).Br(0))
            .Get(2).H(bString).H(utf8Decode).Tee(7).Op(RefIsNull).If(b => b.Fail(UrlDecodeBadUtf8))
            .Get(7),
            str, rec, I32, I32, I32, I32, str);
        // HexEncode(bytes): Convert.ToHexString. b 1, i 2, c 3
        var hexEncode = Add(new[] { str }, str, a => a
            .H(bNew).Set(1)
            .For(2, 0, b => b.Get(0).Len(), b => b
                .Get(0).Get(2).StrGet().Set(3)
                .Get(1).Get(3).I32(4).Op(I32ShrU).H(hexChar).H(bChar)
                .Get(1).Get(3).I32(15).Op(I32And).H(hexChar).H(bChar))
            .Get(1).H(bString),
            rec, I32, I32);
        var base64Char = Add(new[] { I32 }, I32, a => a
            .Get(0).I32(26).Op(I32LtU).If(b => b.Get(0).I32('A').Op(I32Add).Return())
            .Get(0).I32(52).Op(I32LtU).If(b => b.Get(0).I32('a' - 26).Op(I32Add).Return())
            .Get(0).I32(62).Op(I32LtU).If(b => b.Get(0).I32('0' - 52).Op(I32Add).Return())
            .Get(0).I32(62).Op(I32Eq).IfValue(I32, b => b.I32('+'), b => b.I32('/')));
        var base64Value = Add(new[] { I32 }, I32, a => a
            .Get(0).I32('A').Op(I32Sub).I32(25).Op(I32LeU).If(b => b.Get(0).I32('A').Op(I32Sub).Return())
            .Get(0).I32('a').Op(I32Sub).I32(25).Op(I32LeU).If(b => b.Get(0).I32('a' - 26).Op(I32Sub).Return())
            .Get(0).I32('0').Op(I32Sub).I32(9).Op(I32LeU).If(b => b.Get(0).I32('0' - 52).Op(I32Sub).Return())
            .Get(0).I32('+').Op(I32Eq).If(b => b.I32(62).Return())
            .Get(0).I32('/').Op(I32Eq).If(b => b.I32(63).Return())
            .I32(-1));
        // Base64Encode(bytes): Convert.ToBase64String. b 1, i 2, n 3, x 4
        void Sextet(Asm a, int shift) => a.Get(1).Get(4).I32(shift).Op(I32ShrU).I32(63).Op(I32And).H(base64Char).H(bChar);
        var base64Encode = Add(new[] { str }, str, a =>
        {
            a.H(bNew).Set(1).Get(0).Len().Set(3)
                .Loop(b =>
                {
                    b.Get(2).I32(3).Op(I32Add).Get(3).Op(I32GtS).BrIf(1)
                        .Get(0).Get(2).StrGet().I32(16).Op(I32Shl)
                        .Get(0).Get(2).I32(1).Op(I32Add).StrGet().I32(8).Op(I32Shl).Op(I32Or)
                        .Get(0).Get(2).I32(2).Op(I32Add).StrGet().Op(I32Or).Set(4);
                    Sextet(b, 18); Sextet(b, 12); Sextet(b, 6); Sextet(b, 0);
                    b.Get(2).I32(3).Op(I32Add).Set(2).Br(0);
                })
                .Get(3).Get(2).Op(I32Sub).I32(1).Op(I32Eq).If(b =>
                {
                    b.Get(0).Get(2).StrGet().I32(16).Op(I32Shl).Set(4);
                    Sextet(b, 18); Sextet(b, 12);
                    b.Get(1).I32('=').H(bChar).Get(1).I32('=').H(bChar);
                })
                .Get(3).Get(2).Op(I32Sub).I32(2).Op(I32Eq).If(b =>
                {
                    b.Get(0).Get(2).StrGet().I32(16).Op(I32Shl).Get(0).Get(2).I32(1).Op(I32Add).StrGet().I32(8).Op(I32Shl).Op(I32Or).Set(4);
                    Sextet(b, 18); Sextet(b, 12); Sextet(b, 6);
                    b.Get(1).I32('=').H(bChar);
                })
                .Get(1).H(bString);
        }, rec, I32, I32, I32);
        // Base64Decode(s): Convert.FromBase64String, null when invalid.
        // compact 1, i 2, n 3, c 4, pad 5, acc 6, bits 7, out 8, text 9, value 10
        var base64Decode = Add(new[] { str }, str, a => a
            .H(bNew).Set(1).H(bNew).Set(8)
            .For(2, 0, b => b.Get(0).Len(), b => b
                .Get(0).Get(2).StrGet().Tee(4).I32(' ').Op(I32Eq).Get(4).I32('\t').Op(I32Eq).Op(I32Or)
                .Get(4).I32('\r').Op(I32Eq).Op(I32Or).Get(4).I32('\n').Op(I32Eq).Op(I32Or).Op(I32Eqz)
                .If(c => c.Get(1).Get(4).H(bChar)))
            .Get(1).H(bString).Tee(9).Len().Tee(3).I32(3).Op(I32And).If(b => b.NullStr().Return())
            .Get(3).If(b => b
                .Get(9).Get(3).I32(1).Op(I32Sub).StrGet().I32('=').Op(I32Eq).If(c => c
                    .I32(1).Set(5)
                    .Get(9).Get(3).I32(2).Op(I32Sub).StrGet().I32('=').Op(I32Eq).If(d => d.I32(2).Set(5))))
            .For(2, 0, b => b.Get(3).Get(5).Op(I32Sub), b => b
                .Get(9).Get(2).StrGet().H(base64Value).Tee(10).I32(0).Op(I32LtS).If(c => c.NullStr().Return())
                .Get(6).I32(6).Op(I32Shl).Get(10).Op(I32Or).Set(6)
                .Get(7).I32(6).Op(I32Add).Tee(7).I32(8).Op(I32GeS).If(c => c
                    .Get(7).I32(8).Op(I32Sub).Set(7)
                    .Get(8).Get(6).Get(7).Op(I32ShrU).I32(0xFF).Op(I32And).H(bChar)
                    .Get(6).I32(1).Get(7).Op(I32Shl).I32(1).Op(I32Sub).Op(I32And).Set(6)))
            .Get(8).H(bString),
            rec, I32, I32, I32, I32, I32, I32, rec, str, I32);

        // ---- html_entity_decode: WebUtility.HtmlDecode (decision 0093 part 4) ----
        // NumberWhite(c): the white space of .NET number parsing (0x09-0x0D and space).
        var numberWhite = Add(new[] { I32 }, I32, a => a.Get(0).I32(' ').Op(I32Eq).Get(0).I32(9).Op(I32Sub).I32(4).Op(I32LeU).Op(I32Or));
        // ParseUInt(s, from, to, hex): uint.TryParse of s[from..to) with NumberStyles.Integer (or AllowHexSpecifier),
        // trailing NULs allowed like .NET; -1 when it fails. i 4, value 5, digits 6, negative 7, c 8, digit 9
        var parseUInt = Add(new[] { str, I32, I32, I32 }, I64, a =>
        {
            void SkipWhite(Asm b) => b.Loop(c => c
                .Get(4).Get(2).Op(I32GeS).BrIf(1)
                .Get(0).Get(4).StrGet().H(numberWhite).Op(I32Eqz).BrIf(1)
                .Get(4).I32(1).Op(I32Add).Set(4).Br(0));
            a.Get(1).Set(4);
            a.Get(3).Op(I32Eqz).If(b =>
            {
                SkipWhite(b);
                b.Get(4).Get(2).Op(I32LtS).If(c => c
                    .Get(0).Get(4).StrGet().Tee(8).I32('+').Op(I32Eq).IfElse(
                        d => d.Get(4).I32(1).Op(I32Add).Set(4),
                        d => d.Get(8).I32('-').Op(I32Eq).If(e => e.I32(1).Set(7).Get(4).I32(1).Op(I32Add).Set(4))));
            });
            a.Loop(b => b
                .Get(4).Get(2).Op(I32GeS).BrIf(1)
                .Get(0).Get(4).StrGet().Set(8)
                .I32(-1).Set(9)
                .Get(8).I32('0').Op(I32Sub).I32(9).Op(I32LeU).If(c => c.Get(8).I32('0').Op(I32Sub).Set(9))
                .Get(3).Get(8).I32(0x20).Op(I32Or).I32('a').Op(I32Sub).I32(5).Op(I32LeU).Op(I32And)
                    .If(c => c.Get(8).I32(0x20).Op(I32Or).I32('a' - 10).Op(I32Sub).Set(9))
                .Get(9).I32(0).Op(I32LtS).BrIf(1)
                .Get(5).Get(3).IfValue(I64, c => c.I64(16), c => c.I64(10)).Op(I64Mul)
                .Get(9).Op(I64ExtendI32U).Op(I64Add).Tee(5).I64(0xFFFFFFFFL).Op(I64GtU).If(c => c.I64(-1).Return())
                .Get(6).I32(1).Op(I32Add).Set(6)
                .Get(4).I32(1).Op(I32Add).Set(4).Br(0));
            a.Get(6).Op(I32Eqz).If(b => b.I64(-1).Return());
            a.Get(3).Op(I32Eqz).If(SkipWhite);
            a.Loop(b => b
                .Get(4).Get(2).Op(I32GeS).BrIf(1)
                .Get(0).Get(4).StrGet().If(c => c.I64(-1).Return())
                .Get(4).I32(1).Op(I32Add).Set(4).Br(0));
            a.Get(7).Get(5).Op(I64Eqz).Op(I32Eqz).Op(I32And).If(b => b.I64(-1).Return());
            a.Get(5);
        }, I32, I64, I32, I32, I32, I32);
        // EntityLookup(s, from, to): HtmlEntities.Lookup of s[from..to), 0 when unknown. i 3, key 4, c 5, table 6, k 7
        var entityCount = used.Contains(-25) ? HtmlEntityTable.Value.Length / 5 : 0;
        var entityLookup = Add(new[] { str, I32, I32 }, I32, a =>
        {
            a.Get(2).Get(1).Op(I32Sub).I32(1).Op(I32Sub).I32(7).Op(I32GtU).If(b => b.I32(0).Return())
                .Get(1).Set(3)
                .Loop(b => b
                    .Get(3).Get(2).Op(I32GeS).BrIf(1)
                    .Get(0).Get(3).StrGet().Tee(5).I32(0x80).Op(I32GeU).If(c => c.I32(0).Return())
                    .Get(4).I64(8).Op(I64Shl).Get(5).Op(I64ExtendI32U).Op(I64Or).Set(4)
                    .Get(3).I32(1).Op(I32Add).Set(3).Br(0));
            if (entityCount == 0) { a.I32(0); return; }
            a.Table(context, entityTable, HtmlEntityTable.Value).Set(6)
                .For(7, 0, b => b.I32(entityCount), b =>
                {
                    for (var part = 0; part < 4; part++)
                    {
                        b.Get(6).Get(7).I32(5).Op(I32Mul).I32(part).Op(I32Add).StrGet().Op(I64ExtendI32U).I64(48 - 16 * part).Op(I64Shl);
                        if (part > 0) b.Op(I64Or);
                    }
                    b.Get(4).Op(I64Eq).If(c => c.Get(6).Get(7).I32(5).Op(I32Mul).I32(4).Op(I32Add).StrGet().Return());
                })
                .I32(0);
        }, I32, I64, I32, str, I32);
        // HtmlDecode(s): b 1, i 2, n 3, c 4, j 5, value 6, x 7, handled 8
        var htmlDecode = Add(new[] { str }, str, a => a
            .H(bNew).Set(1).Get(0).Len().Set(3)
            .For(2, 0, b => b.Get(3), b => b
                .I32(0).Set(8)
                .Get(0).Get(2).StrGet().Tee(4).I32('&').Op(I32Eq).If(c => c
                    .Get(2).I32(1).Op(I32Add).Set(5)
                    .Loop(d => d
                        .Get(5).Get(3).Op(I32GeS).BrIf(1)
                        .Get(0).Get(5).StrGet().Tee(7).I32(';').Op(I32Eq).Get(7).I32('&').Op(I32Eq).Op(I32Or).BrIf(1)
                        .Get(5).I32(1).Op(I32Add).Set(5).Br(0))
                    .Get(5).Get(3).Op(I32LtS).IfValue(I32, d => d.Get(0).Get(5).StrGet().I32(';').Op(I32Eq), d => d.I32(0))
                    .If(d => d
                        .Get(5).Get(2).Op(I32Sub).I32(2).Op(I32GtS)
                        .IfValue(I32, e => e.Get(0).Get(2).I32(1).Op(I32Add).StrGet().I32('#').Op(I32Eq), e => e.I32(0))
                        .IfElse(e => e
                            .Get(0).Get(2).I32(2).Op(I32Add).StrGet().I32(0x20).Op(I32Or).I32('x').Op(I32Eq).Set(7)
                            .Get(0).Get(2).I32(2).Op(I32Add).Get(7).Op(I32Add).Get(5).Get(7).H(parseUInt).Tee(6)
                            .I64(0xD800).Op(I64LtU)
                            .Get(6).I64(0xDFFF).Op(I64GtU).Get(6).I64(0x10FFFF).Op(I64LeU).Op(I32And).Op(I32Or)
                            .If(f => f
                                .Get(6).I64(0xFFFF).Op(I64LeU).IfElse(
                                    g => g.Get(1).Get(6).Op(I32WrapI64).H(bChar),
                                    g => g
                                        .Get(1).Get(6).Op(I32WrapI64).I32(0x10000).Op(I32Sub).I32(10).Op(I32ShrU).I32(0xD800).Op(I32Add).H(bChar)
                                        .Get(1).Get(6).Op(I32WrapI64).I32(0x3FF).Op(I32And).I32(0xDC00).Op(I32Add).H(bChar))
                                .Get(5).Set(2).I32(1).Set(8)),
                          e => e
                            .Get(0).Get(2).I32(1).Op(I32Add).Get(5).H(entityLookup).Tee(7)
                            .If(f => f.Get(1).Get(7).H(bChar).Get(5).Set(2).I32(1).Set(8)))))
                .Get(8).Op(I32Eqz).If(c => c.Get(1).Get(4).H(bChar)))
            .Get(1).H(bString),
            rec, I32, I32, I32, I32, I64, I32, I32);

        // ---- filter steps: one scheduler turn of the VM's builtin filter context ----
        var full = Add(new[] { rec }, I32, a => a
            .Get(0).Item(PipeCapacity).AsInt31().Tee(1).I32(0).Op(I32GeS)
            .Get(0).Item(PipeValues).AsRecord().H(p.QCount).Get(1).Op(I32GeS).Op(I32And),
            I32);
        // Transform(value, argument, index): the converted value; for startswith/contains/strstr null means no match.
        var transform = Add(new[] { str, str, I32 }, str, a =>
        {
            void When(int index, Action<Asm> body) => a.Get(2).I32(index).Op(I32Eq).If(b => { body(b); b.Return(); });
            foreach (var index in used)
            {
                switch (index)
                {
                    case -1: When(index, b => b.Get(0).I32(0).H(caseMap)); break;
                    case -2: When(index, b => b.Get(0).I32(1).H(caseMap)); break;
                    case -3: When(index, b => b.Get(0).I32(1).H(trim)); break;
                    case -4: When(index, b => b.Get(0).I32(2).H(trim)); break;
                    case -5: When(index, b => b.Get(0).I32(3).H(trim)); break;
                    case -7: When(index, b => b.Get(0).Get(1).I32(0).H(matchAt).IfValue(str, c => c.Get(0), c => c.NullStr())); break;
                    case -8: When(index, b => b.Get(0).Get(1).I32(0).H(indexOf).I32(0).Op(I32GeS).IfValue(str, c => c.Get(0), c => c.NullStr())); break;
                    case -9: When(index, b => b.Get(0).Get(1).I32(0).H(indexOf).Tee(3).I32(0).Op(I32GeS)
                        .IfValue(str, c => c.Get(0).Get(3).Get(0).Len().H(subStr), c => c.NullStr())); break;
                    case -11 or -12 or -13: When(index, b => b.Get(0).I32(index).H(caseStyle)); break;
                    case -14: When(index, b => b.Get(0).Table(context, regexTable, RegexEscapeTable.Value).H(replaceChars)); break;
                    case -19: When(index, b => b.Get(0).H(urlEncode)); break;
                    case -20: When(index, b => b.Get(0).H(urlDecode)); break;
                    case -22: When(index, b => b.Get(0).Table(context, htmlTable, HtmlEscapeTable).H(replaceChars)); break;
                    case -23: When(index, b => b.Get(0)
                        .Lit(context, "&quot;").Lit(context, "\"").H(replaceAll)
                        .Lit(context, "&#39;").Lit(context, "'").H(replaceAll)
                        .Lit(context, "&gt;").Lit(context, ">").H(replaceAll)
                        .Lit(context, "&lt;").Lit(context, "<").H(replaceAll)
                        .Lit(context, "&amp;").Lit(context, "&").H(replaceAll)); break;
                    case -25: When(index, b => b.Get(0).H(htmlDecode)); break;
                    case -26: When(index, b => b.Get(0).H(stripTags)); break;
                }
            }
            a.Op(0x00);
        }, I32);
        // Steps return StepContinue (requeue), StepSuspend (waiting) or StepDone, like RunContextQuantum.
        Asm Begin(Asm a) => a.Get(0).Item(CtxInput).AsRecord().Set(1).Get(0).Item(CtxOutput).AsRecord().Set(2);
        Asm InputCount(Asm a) => a.Get(1).Item(PipeValues).AsRecord().H(p.QCount);
        Asm InputOpen(Asm a) => a.Get(1).Item(PipeClosed).AsInt31().Op(I32Eqz);
        Asm WaitInput(Asm a) => a.Get(1).Get(0).H(p.WaitRead).I32(StepSuspend).Return();
        Asm Pop(Asm a) => a.Get(1).Item(PipeValues).AsRecord().H(p.QPop);
        Asm CanWrite(Asm a) => a
            .Get(2).Item(PipeClosed).AsInt31().If(b => b.Fail(ClosedPipeWrite))
            .Get(2).H(full).If(b => b.Get(2).Get(0).H(p.WaitWrite).I32(StepSuspend).Return());
        Asm Output(Asm a, Action<Asm> value) { a.Get(2).Item(PipeValues).AsRecord(); value(a); return a.H(p.QPush); }
        Asm SetState(Asm a, int stateLocal, int flag) => a.Put(0, CtxState, b => b.Get(stateLocal).I32(flag).Op(I32Or).Tee(stateLocal).Int31());
        Asm Done(Asm a) => a.Get(2).H(p.Close).I32(StepDone);

        // MapStep(context): the per-value string filters. in 1, out 2, value 3, result 4, index 5
        var mapStep = Add(new[] { rec }, I32, a =>
        {
            Begin(a).Get(0).Item(CtxFunction).AsInt31().Set(5);
            InputCount(a).Op(I32Eqz).If(b => { InputOpen(b).If(c => WaitInput(c)); Done(b).Return(); });
            CanWrite(a);
            Pop(a).AsString().Set(3)
                .Get(3).Get(0).Item(CtxArgument).AsString().Get(5).H(transform).Set(4)
                .Get(5).I32(9).Op(I32Add).I32(2).Op(I32LeU).If(b =>
                {
                    b.Get(4).Op(RefIsNull).Op(I32Eqz).If(c => Output(c, d => d.Get(4)).Get(2).H(p.WakeReader));
                    b.Get(1).H(p.WakeWriter).Get(2).H(p.Schedule).I32(StepContinue).Return();
                });
            Output(a, b => b.Get(4)).Get(1).H(p.WakeWriter).Get(2).H(p.WakeReader).Get(2).H(p.Schedule).I32(StepContinue);
        }, rec, rec, str, str, I32);
        // JoinStep(context): join, bin2hex and base64encode gather everything, then write one string.
        // in 1, out 2, state 3, buffer 4, index 5
        var gatherStep = Add(new[] { rec }, I32, a =>
        {
            Begin(a).Get(0).Item(CtxState).AsInt31().Set(3).Get(0).Item(CtxA).AsRecord().Set(4).Get(0).Item(CtxFunction).AsInt31().Set(5);
            InputCount(a).If(b =>
            {
                b.Get(5).I32(-10).Op(I32Eq).IfElse(c =>
                {
                    c.Get(3).I32(StJoined).Op(I32And).If(d => d.Get(4).Get(0).Item(CtxArgument).AsString().H(bStr));
                    c.Get(4); Pop(c).AsString().H(bStr);
                    SetState(c, 3, StJoined);
                }, c => { c.Get(4); Pop(c).AsInt31().H(bChar); });
                b.Get(1).H(p.WakeWriter).I32(StepContinue).Return();
            });
            InputOpen(a).If(b => WaitInput(b));
            a.Get(3).I32(StEmitted).Op(I32And).Op(I32Eqz).If(b =>
            {
                CanWrite(b);
                Output(b, c => c.Get(5).I32(-15).Op(I32Eq).IfValue(str, d => d.Get(4).H(bString).H(hexEncode),
                    d => d.Get(5).I32(-16).Op(I32Eq).IfValue(str, e => e.Get(4).H(bString).H(base64Encode), e => e.Get(4).H(bString))));
                SetState(b, 3, StEmitted).Get(2).H(p.WakeReader).Get(2).H(p.Schedule).I32(StepContinue).Return();
            });
            Done(a);
        }, rec, rec, I32, rec, I32);
        // DecodeStep(context): base64decode writes bytes one per turn; utf8 writes one string.
        // in 1, out 2, state 3, buffer 4, decoded 5, index 6, function 7
        var decodeStep = Add(new[] { rec }, I32, a =>
        {
            Begin(a).Get(0).Item(CtxState).AsInt31().Set(3).Get(0).Item(CtxA).AsRecord().Set(4).Get(0).Item(CtxFunction).AsInt31().Set(7);
            a.Get(3).I32(StDecoded).Op(I32And).Op(I32Eqz).If(b =>
            {
                InputCount(b).If(c =>
                {
                    c.Get(7).I32(-17).Op(I32Eq).IfElse(d => { d.Get(4); Pop(d).AsString().H(bStr); }, d => { d.Get(4); Pop(d).AsInt31().H(bChar); });
                    c.Get(1).H(p.WakeWriter).I32(StepContinue).Return();
                });
                InputOpen(b).If(c => WaitInput(c));
                b.Get(7).I32(-17).Op(I32Eq).IfElse(
                    c => c.Get(4).H(bString).H(base64Decode).Tee(5).Op(RefIsNull).If(d => d.Fail(BadBase64)),
                    c => c.Get(4).H(bString).H(utf8Decode).Tee(5).Op(RefIsNull).If(d => d.Fail(BadUtf8)));
                b.Put(0, CtxB, c => c.Get(5));
                SetState(b, 3, StDecoded);
            });
            a.Get(0).Item(CtxB).AsString().Set(5).Get(0).Item(CtxIndex).AsInt31().Set(6);
            a.Get(7).I32(-17).Op(I32Eq).IfElse(b => b.Get(6).Get(5).Len().Op(I32LtS).If(c =>
            {
                CanWrite(c);
                Output(c, d => d.Get(5).Get(6).StrGet().Int31());
                c.Put(0, CtxIndex, d => d.Get(6).I32(1).Op(I32Add).Int31())
                    .Get(2).H(p.WakeReader).Get(2).H(p.Schedule).I32(StepContinue).Return();
            }), b => b.Get(3).I32(StEmitted).Op(I32And).Op(I32Eqz).If(c =>
            {
                CanWrite(c);
                Output(c, d => d.Get(5));
                SetState(c, 3, StEmitted).Get(2).H(p.WakeReader).Get(2).H(p.Schedule).I32(StepContinue).Return();
            }));
            Done(a);
        }, rec, rec, I32, rec, str, I32, I32);
        // LineSplitStep(context): in 1, out 2, line buffer 3, pending lines 4, chunk 5, i 6, c 7, line 8
        var lineSplitStep = Add(new[] { rec }, I32, a =>
        {
            Begin(a).Get(0).Item(CtxA).AsRecord().Set(3).Get(0).Item(CtxB).AsRecord().Set(4);
            a.Get(4).H(p.QCount).Op(I32Eqz).If(b => InputCount(b).IfElse(c =>
            {
                Pop(c).AsString().Set(5)
                    .For(6, 0, d => d.Get(5).Len(), d => d
                        .Get(5).Get(6).StrGet().Tee(7).I32('\n').Op(I32Eq).IfElse(e => e
                            .Get(3).H(bString).Set(8)
                            .Get(8).Len().If(f => f.Get(8).Get(8).Len().I32(1).Op(I32Sub).StrGet().I32('\r').Op(I32Eq)
                                .If(g => g.Get(8).I32(0).Get(8).Len().I32(1).Op(I32Sub).H(subStr).Set(8)))
                            .Get(4).Get(8).H(p.QPush).Get(3).H(bClear),
                          e => e.Get(3).Get(7).H(bChar)))
                    .Get(1).H(p.WakeWriter);
            }, c => InputOpen(c).IfElse(d => WaitInput(d), d => d
                .Get(3).Item(1).AsInt31().IfElse(e => e.Get(4).Get(3).H(bString).H(p.QPush).Get(3).H(bClear), e => Done(e).Return()))));
            a.Get(4).H(p.QCount).Op(I32Eqz).If(b =>
            {
                InputCount(b).Op(I32Eqz); InputOpen(b).Op(I32And).If(c => WaitInput(c));
                b.I32(StepContinue).Return();
            });
            CanWrite(a);
            Output(a, b => b.Get(4).H(p.QPop)).Get(2).H(p.WakeReader).Get(2).H(p.Schedule).I32(StepContinue);
        }, rec, rec, rec, rec, str, I32, I32, str);
        var parts = new StepParts(InputCount, InputOpen, WaitInput, Pop, CanWrite, Output, SetState, Done);
        var sortStep = used.Contains(-32) ? AddSortHelpers(context, p, add, Begin, parts) : -1;
        // ValueStep(context): csvenode, csvdecode, parse_str and json, one value per turn (decision 0093 part 4).
        // in 1, out 2, function 3, value 4, result 5
        var valueStep = -1;
        if (used.Any(i => i is -27 or -28 or -29 or -30 or -34))
        {
            var text = new TextHelpers(bNew, bChar, bStr, bString, bClear, matchAt, utf8Decode, hexValue);
            var table = AddTableFilterHelpers(context, p, add, text);
            var numberFormat = used.Contains(-30) ? AddNumberFormatHelper(context, add, text) : -1;
            valueStep = Add(new[] { rec }, I32, a =>
            {
                Begin(a).Get(0).Item(CtxFunction).AsInt31().Set(3);
                InputCount(a).Op(I32Eqz).If(b => { InputOpen(b).If(c => WaitInput(c)); Done(b).Return(); });
                a.Get(1).Item(PipeValues).AsRecord().I32(0).H(p.QAt).Set(4);
                // json decodes before it checks the output, like the VM
                a.Get(3).I32(-34).Op(I32Eq).If(b => b.Get(4).AsString().Get(0).Item(CtxArgument).AsString().H(table.Json).Set(5));
                CanWrite(a);
                a.Get(3).I32(-34).Op(I32Ne).If(b => b
                    .Get(3).I32(-27).Op(I32Eq).IfValue(AnyRef, c => c.Get(4).H(table.CsvEncode), c => c
                        .Get(3).I32(-28).Op(I32Eq).IfValue(AnyRef, d => d.Get(4).AsString().H(table.CsvDecode), d =>
                        {
                            if (numberFormat >= 0)
                                d.Get(3).I32(-30).Op(I32Eq).IfValue(AnyRef, e => e.Get(4).Get(0).Item(CtxArgument).AsString().H(numberFormat),
                                    e => e.Get(4).AsString().H(table.ParseStr));
                            else d.Get(4).AsString().H(table.ParseStr);
                        }))
                    .Set(5));
                Pop(a).Drop();
                Output(a, b => b.Get(5)).Get(1).H(p.WakeWriter).Get(2).H(p.WakeReader).Get(2).H(p.Schedule).I32(StepContinue);
            }, rec, rec, I32, AnyRef, AnyRef);
        }
        var hashStep = used.Any(HashFilters.Contains)
            ? AddHashHelpers(p, add, Begin, parts, new TextHelpers(bNew, bChar, bStr, bString, bClear, matchAt, utf8Decode, hexValue))
            : -1;
        var stages = AddStageHelpers(context, p, add, transform, Begin, parts);
        // BindBuiltin(input, output, argument, function): a standard filter context, scheduled like Bind. context 4
        p.BindBuiltin = Add(new[] { rec, rec, str, I32 }, null, a => a
            .GGet(p.NextId).Op(I32WrapI64).Int31().Get(3).Int31().Get(0).Get(1).I32(0).Int31().NullAny().NullAny()
            .Get(2).H(bNew).H(p.QNew).I32(0).Int31().I32(0).Int31()
            .Gc(0x08, RecordType, BuiltinContextLength).Set(4)
            .GGet(p.NextId).I64(1).Op(I64Add).GSet(p.NextId)
            .Get(0).Item(PipeFilters).AsRecord().Get(4).H(p.QPush)
            .Get(0).Item(PipeClosed).AsInt31().Get(0).Item(PipeValues).AsRecord().H(p.QCount).Op(I32Or).If(b => b.Get(0).H(p.Schedule)),
            rec);
        // BuiltinRun(context): the steps of a standard filter context until it completes. result 1, function 2
        Asm Is(Asm a, params int[] functions)
        {
            a.I32(0);
            foreach (var function in functions) a.Get(2).I32(function).Op(I32Eq).Op(I32Or);
            return a;
        }
        p.BuiltinRun = Add(new[] { rec }, null, a => a
            .Loop(b =>
            {
                b.Get(0).Item(CtxFunction).AsInt31().Set(2);
                if (stages.Conditional >= 0)
                    b.Get(2).I32(ConditionalStageCode + 1).Op(I32LtS).IfValue(I32,
                        c => c.Get(2).I32(WhileStageCode).Op(I32GtS).IfValue(I32, d => d.Get(0).H(stages.Conditional), d => d.Get(0).H(stages.WhileMap)),
                        c => BuiltinStep(c));
                else BuiltinStep(b);
                b.Tee(1)
                    .I32(StepDone).Op(I32Eq).BrIf(1)
                    .Get(1).I32(StepContinue).Op(I32Eq).H(p.Yield).Br(0);
            }),
            I32, I32);
        Asm BuiltinStep(Asm b) => hashStep >= 0
            ? Is(b, HashFilters).IfValue(I32, c => c.Get(0).H(hashStep), c => SortOrOtherStep(c))
            : SortOrOtherStep(b);
        Asm SortOrOtherStep(Asm b) => sortStep >= 0
            ? Is(b, -32).IfValue(I32, c => c.Get(0).H(sortStep), c => OtherStep(c))
            : OtherStep(b);
        Asm OtherStep(Asm b) => valueStep >= 0
            ? Is(b, -27, -28, -29, -30, -34).IfValue(I32, c => c.Get(0).H(valueStep), c => ScalarStep(c))
            : ScalarStep(b);
        Asm ScalarStep(Asm b) =>
                Is(b, -6).IfValue(I32, c => c.Get(0).H(lineSplitStep), c => Is(c, -10, -15, -16).IfValue(I32, d => d.Get(0).H(gatherStep),
                    d => Is(d, -17, -18).IfValue(I32, e => e.Get(0).H(decodeStep), e => e.Get(0).H(mapStep))));
    }
}
