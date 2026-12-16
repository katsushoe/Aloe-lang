using System.Text.Json.Nodes;
using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0093 (W16 part 4): csvenode, csvdecode, parse_str and json in direct WASM. Each gives the VM's result for
/// every input the VM accepts and fails (traps) on every input the VM rejects; an uncaught filter failure fails the run
/// in both, so the messages need not match.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private static readonly Failure CsvBadRecord = new("VmException", "The csvdecode standard filter received an invalid record.");
    private static readonly Failure ParseStrBadText = new("VmException", "The parse_str standard filter received invalid text.");
    private static readonly Failure JsonBadItem = new("VmException", "A json input item does not match its struct.");
    private const int JsonInt = 0, JsonBool = 1, JsonString = 2;

    /// <summary>The string helpers the table filters build on.</summary>
    private sealed record TextHelpers(int New, int Char, int Str, int String, int Clear, int MatchAt, int Utf8Decode, int HexValue);

    /// <summary>The json descriptor of the bind at ip: the field count, then per field its kind, name length and name.</summary>
    private static string JsonDescriptor(Module module, int ip)
    {
        if (ip < 2 || module.Code[ip - 2].Opcode != EnumOpcode.PushConst ||
            module.Constants[module.Code[ip - 2].Operand0] is not { Kind: EnumValueKind.String } text)
            throw new NotSupportedException("Direct WASM expects a constant json schema.");
        var fields = (JsonNode.Parse(text.AsString)?["fields"]?.AsArray()) ?? throw new NotSupportedException("The json schema is invalid.");
        var descriptor = new System.Text.StringBuilder().Append((char)fields.Count);
        foreach (var field in fields)
        {
            var name = field!["name"]!.GetValue<string>();
            descriptor.Append((char)(field["type"]!.GetValue<string>() switch
            {
                "int" => JsonInt,
                "bool" => JsonBool,
                "string" => JsonString,
                var other => throw new NotSupportedException($"Direct WASM does not support json {other} fields.")
            })).Append((char)name.Length).Append(name);
        }
        return descriptor.ToString();
    }

    private static (int CsvEncode, int CsvDecode, int ParseStr, int Json) AddTableFilterHelpers(ExceptionContext context, PipeContext p,
        Func<int[], int?, Action<Asm>, int[], int> add, TextHelpers t)
    {
        var rec = NullableReference(RecordType);
        var str = NullableReference(StringType);
        var strs = NullableReference(StringArrayType);
        int Add(int[] parameters, int? result, Action<Asm> body, params int[] locals) => add(parameters, result, body, locals);
        Asm IsAny(Asm a, int local, params char[] characters)
        {
            a.I32(0);
            foreach (var c in characters) a.Get(local).I32(c).Op(I32Eq).Op(I32Or);
            return a;
        }
        // Char(s, i, n): s[i] when i < n, else -1.
        var charAt = Add(new[] { str, I32, I32 }, I32, a => a
            .Get(1).Get(2).Op(I32LtS).IfValue(I32, b => b.Get(0).Get(1).StrGet(), b => b.I32(-1)));

        // ---- csvenode: EncodeCsvRecord. array 1, n 2, i 3, field 4, b 5, j 6, c 7, quote 8 ----
        var csvEncode = Add(new[] { AnyRef }, str, a => a
            .Get(0).Gc(0x17, StringArrayType).Tee(1).Len().Set(2)
            .H(t.New).Set(5)
            .For(3, 0, b => b.Get(2), b => b
                .Get(3).If(c => c.Get(5).I32(',').H(t.Char))
                .Get(1).Get(3).Gc(0x0B, StringArrayType).Set(4)
                .Get(2).I32(1).Op(I32Eq).Get(4).Len().Op(I32Eqz).Op(I32And).IfElse(
                    c => c.Get(5).I32('"').H(t.Char).Get(5).I32('"').H(t.Char),
                    c => c.I32(0).Set(8)
                        .For(6, 0, d => d.Get(4).Len(), d =>
                        {
                            d.Get(4).Get(6).StrGet().Set(7);
                            IsAny(d, 7, ',', '"', '\r', '\n').If(e => e.I32(1).Set(8));
                        })
                        .Get(8).IfElse(
                            d => d.Get(5).I32('"').H(t.Char)
                                .For(6, 0, e => e.Get(4).Len(), e => e
                                    .Get(4).Get(6).StrGet().Tee(7).I32('"').Op(I32Eq).If(f => f.Get(5).I32('"').H(t.Char))
                                    .Get(5).Get(7).H(t.Char))
                                .Get(5).I32('"').H(t.Char),
                            d => d.Get(5).Get(4).H(t.Str))))
            .Get(5).H(t.String),
            strs, I32, I32, str, rec, I32, I32, I32);

        // ---- csvdecode: DecodeCsvRecord. fields 1, b 2, pos 3, n 4, c 5, closed 6, array 7, i 8 ----
        var csvDecode = Add(new[] { str }, AnyRef, a => a
            .H(p.QNew).Set(1).Get(0).Len().Set(4)
            .Get(4).If(b => b.H(t.New).Set(2).Loop(c =>
            {
                c.Get(0).Get(3).Get(4).H(charAt).I32('"').Op(I32Eq).IfElse(
                    d => d.Get(3).I32(1).Op(I32Add).Set(3).I32(0).Set(6)
                        .Loop(e => e
                            .Get(3).Get(4).Op(I32GeS).BrIf(1)
                            .Get(0).Get(3).StrGet().Set(5).Get(3).I32(1).Op(I32Add).Set(3)
                            .Get(5).I32('"').Op(I32Ne).If(f => f.Get(2).Get(5).H(t.Char).Br(1))
                            .Get(0).Get(3).Get(4).H(charAt).I32('"').Op(I32Eq)
                                .If(f => f.Get(2).I32('"').H(t.Char).Get(3).I32(1).Op(I32Add).Set(3).Br(1))
                            .I32(1).Set(6).Br(1))
                        .Get(6).Op(I32Eqz).If(e => e.Fail(CsvBadRecord))
                        .Get(3).Get(4).Op(I32LtS).IfValue(I32, e => e.Get(0).Get(3).StrGet().I32(',').Op(I32Ne), e => e.I32(0))
                        .If(e => e.Fail(CsvBadRecord)),
                    d => d.Loop(e =>
                    {
                        e.Get(3).Get(4).Op(I32GeS).BrIf(1)
                            .Get(0).Get(3).StrGet().Tee(5).I32(',').Op(I32Eq).BrIf(1)
                            .Get(3).I32(1).Op(I32Add).Set(3);
                        IsAny(e, 5, '"', '\r', '\n').If(f => f.Fail(CsvBadRecord));
                        e.Get(2).Get(5).H(t.Char).Br(0);
                    }));
                c.Get(1).Get(2).H(t.String).H(p.QPush).Get(2).H(t.Clear)
                    .Get(3).Get(4).Op(I32Eq).BrIf(1)
                    .Get(3).I32(1).Op(I32Add).Tee(3).Get(4).Op(I32Eq).If(d => d.Get(1).Lit(context, "").H(p.QPush).Br(2))
                    .Br(0);
            }))
            .Get(1).H(p.QCount).Gc(0x07, StringArrayType).Set(7)
            .For(8, 0, b => b.Get(7).Len(), b => b.Get(7).Get(8).Get(1).H(p.QPop).AsString().Gc(0x0E, StringArrayType))
            .Get(7),
            rec, rec, I32, I32, I32, I32, strs, I32);

        // ---- parse_str: DecodeQueryComponent(s, from, to). bytes 3, i 4, c 5, high 6, low 7, cp 8 ----
        var queryDecode = Add(new[] { str, I32, I32 }, str, a => a
            .H(t.New).Set(3).Get(1).Set(4)
            .Loop(b => b
                .Get(4).Get(2).Op(I32GeS).BrIf(1)
                .Get(0).Get(4).StrGet().Set(5)
                .Get(5).I32('%').Op(I32Eq).If(c => c
                    .Get(4).I32(2).Op(I32Add).Get(2).Op(I32GeS).If(d => d.Fail(ParseStrBadText))
                    .Get(0).Get(4).I32(1).Op(I32Add).StrGet().H(t.HexValue).Tee(6)
                    .Get(0).Get(4).I32(2).Op(I32Add).StrGet().H(t.HexValue).Tee(7).Op(I32Or).I32(0).Op(I32LtS).If(d => d.Fail(ParseStrBadText))
                    .Get(3).Get(6).I32(4).Op(I32Shl).Get(7).Op(I32Or).H(t.Char)
                    .Get(4).I32(3).Op(I32Add).Set(4).Br(1))
                .Get(5).I32('+').Op(I32Eq).If(c => c.Get(3).I32(' ').H(t.Char).Get(4).I32(1).Op(I32Add).Set(4).Br(1))
                .Get(5).I32(0xD800).Op(I32Sub).I32(0x7FF).Op(I32LeU).IfElse(
                    c => c
                        .Get(5).I32(0xDBFF).Op(I32GtU).If(d => d.Fail(ParseStrBadText))
                        .Get(0).Get(4).I32(1).Op(I32Add).Get(2).H(charAt).Tee(7).I32(0xDC00).Op(I32Sub).I32(0x3FF).Op(I32GtU)
                            .If(d => d.Fail(ParseStrBadText))
                        .Get(5).I32(0xD800).Op(I32Sub).I32(10).Op(I32Shl).Get(7).I32(0xDC00).Op(I32Sub).Op(I32Or).I32(0x10000).Op(I32Add).Set(8)
                        .Get(4).I32(2).Op(I32Add).Set(4),
                    c => c.Get(5).Set(8).Get(4).I32(1).Op(I32Add).Set(4))
                .Get(8).I32(0x80).Op(I32LtU).IfElse(c => c.Get(3).Get(8).H(t.Char), c => c
                    .Get(8).I32(0x800).Op(I32LtU).IfElse(
                        d => d.Get(3).Get(8).I32(6).Op(I32ShrU).I32(0xC0).Op(I32Or).H(t.Char),
                        d => d.Get(8).I32(0x10000).Op(I32LtU).IfElse(
                            e => e.Get(3).Get(8).I32(12).Op(I32ShrU).I32(0xE0).Op(I32Or).H(t.Char),
                            e => e.Get(3).Get(8).I32(18).Op(I32ShrU).I32(0xF0).Op(I32Or).H(t.Char)
                                .Get(3).Get(8).I32(12).Op(I32ShrU).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(t.Char))
                            .Get(3).Get(8).I32(6).Op(I32ShrU).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(t.Char))
                    .Get(3).Get(8).I32(0x3F).Op(I32And).I32(0x80).Op(I32Or).H(t.Char))
                .Br(0))
            .Get(3).H(t.String).H(t.Utf8Decode).Tee(0).Op(RefIsNull).If(b => b.Fail(ParseStrBadText))
            .Get(0),
            rec, I32, I32, I32, I32, I32);
        // StrEq(a, b): ordinal equality.
        var strEq = Add(new[] { str, str }, I32, a => a
            .Get(0).Len().Get(1).Len().Op(I32Eq).IfValue(I32, b => b.Get(0).Get(1).I32(0).H(t.MatchAt), b => b.I32(0)));
        // ParseStr(s): ParseQueryString as a map:string[]|string[] (keys keep their first position, values the last).
        // items 1, count 2, start 3, end 4, sep 5, i 6, key 7, value 8, n 9, j 10
        var parseStr = Add(new[] { str }, AnyRef, a => a
            .Get(0).Len().Set(9).I32(1).Set(2)
            .For(6, 0, b => b.Get(9), b => b.Get(0).Get(6).StrGet().I32('&').Op(I32Eq).If(c => c.Get(2).I32(1).Op(I32Add).Set(2)))
            .Get(2).I32(2).Op(I32Mul).Gc(0x07, RecordType).Set(1).I32(0).Set(2)
            .Loop(b => b
                .Get(3).Get(9).Op(I32GtS).BrIf(1)
                .Get(3).Set(4)
                .Loop(c => c
                    .Get(4).Get(9).Op(I32GeS).BrIf(1)
                    .Get(0).Get(4).StrGet().I32('&').Op(I32Eq).BrIf(1)
                    .Get(4).I32(1).Op(I32Add).Set(4).Br(0))
                .Get(4).Get(3).Op(I32GtS).If(c => c
                    .I32(-1).Set(5)
                    .For(6, 0, d => d.Get(4).Get(3).Op(I32Sub), d => d
                        .Get(0).Get(3).Get(6).Op(I32Add).StrGet().I32('=').Op(I32Eq).If(e => e.Get(3).Get(6).Op(I32Add).Set(5).Br(2)))
                    .Get(5).I32(0).Op(I32LtS).IfElse(
                        d => d.Get(0).Get(3).Get(4).H(queryDecode).Set(7).Lit(context, "").Set(8),
                        d => d.Get(0).Get(3).Get(5).H(queryDecode).Set(7).Get(0).Get(5).I32(1).Op(I32Add).Get(4).H(queryDecode).Set(8))
                    .I32(0).Set(10)
                    .Loop(d => d
                        .Get(10).Get(2).Op(I32GeS).BrIf(1)
                        .Get(1).Get(10).I32(2).Op(I32Mul).ArrayGet().AsString().Get(7).H(strEq).If(e => e
                            .Get(1).Get(10).I32(2).Op(I32Mul).I32(1).Op(I32Add).Get(8).ArraySet()
                            .Get(2).I32(1).Op(I32Add).Set(10).Br(2))
                        .Get(10).I32(1).Op(I32Add).Set(10).Br(0))
                    .Get(10).Get(2).Op(I32Eq).If(d => d
                        .Get(1).Get(2).I32(2).Op(I32Mul).Get(7).ArraySet()
                        .Get(1).Get(2).I32(2).Op(I32Mul).I32(1).Op(I32Add).Get(8).ArraySet()
                        .Get(2).I32(1).Op(I32Add).Set(2)))
                .Get(4).I32(1).Op(I32Add).Set(3).Br(0))
            .Lit(context, "map:string[]|string[]").Get(1).Get(2).Int31().Gc(0x08, RecordType, 3),
            rec, I32, I32, I32, I32, I32, str, str, I32, I32);

        // ---- json: JsonDocument.Parse plus the VM's struct checks ----
        // JsonWs(s, pos): pos after JSON white space.
        var jsonWs = Add(new[] { str, I32 }, I32, a => a
            .Loop(b =>
            {
                b.Get(0).Get(1).Get(0).Len().H(charAt).Set(2);
                IsAny(b, 2, ' ', '\t', '\n', '\r').Op(I32Eqz).BrIf(1);
                b.Get(1).I32(1).Op(I32Add).Set(1).Br(0);
            })
            .Get(1),
            I32);
        // JsonStringEnd(s, pos): the position after the string starting with the quote at pos. n 2, c 3, k 4
        var jsonStringEnd = Add(new[] { str, I32 }, I32, a => a
            .Get(0).Len().Set(2).Get(1).I32(1).Op(I32Add).Set(1)
            .Loop(b =>
            {
                b.Get(1).Get(2).Op(I32GeS).If(c => c.Fail(JsonBadItem))
                    .Get(0).Get(1).StrGet().Tee(3).I32('"').Op(I32Eq).If(c => c.Get(1).I32(1).Op(I32Add).Return())
                    .Get(3).I32(0x20).Op(I32LtU).If(c => c.Fail(JsonBadItem))
                    .Get(1).I32(1).Op(I32Add).Set(1)
                    .Get(3).I32('\\').Op(I32Eq).If(c =>
                    {
                        c.Get(0).Get(1).Get(2).H(charAt).Set(3).Get(1).I32(1).Op(I32Add).Set(1);
                        c.Get(3).I32('u').Op(I32Eq).If(d => d
                            .For(4, 0, e => e.I32(4), e => e
                                .Get(0).Get(1).Get(4).Op(I32Add).Get(2).H(charAt).H(t.HexValue).I32(0).Op(I32LtS).If(f => f.Fail(JsonBadItem)))
                            .Get(1).I32(4).Op(I32Add).Set(1).Br(2));
                        IsAny(c, 3, '"', '\\', '/', 'b', 'f', 'n', 'r', 't').Op(I32Eqz).If(d => d.Fail(JsonBadItem));
                    });
                b.Br(0);
            })
            .Op(0x00),
            I32, I32, I32);
        // JsonStringValue(s, from, to): the unescaped text of a checked string; well-formed UTF-16 only.
        // b 3, i 4, c 5, k 6, v 7
        var jsonStringValue = Add(new[] { str, I32, I32 }, str, a => a
            .H(t.New).Set(3).Get(1).Set(4)
            .Loop(b => b
                .Get(4).Get(2).Op(I32GeS).BrIf(1)
                .Get(0).Get(4).StrGet().Set(5)
                .Get(5).I32('\\').Op(I32Ne).If(c => c.Get(3).Get(5).H(t.Char).Get(4).I32(1).Op(I32Add).Set(4).Br(1))
                .Get(0).Get(4).I32(1).Op(I32Add).StrGet().Set(5)
                .Get(5).I32('u').Op(I32Eq).If(c => c
                    .I32(0).Set(7)
                    .For(6, 2, d => d.I32(6), d => d.Get(7).I32(4).Op(I32Shl).Get(0).Get(4).Get(6).Op(I32Add).StrGet().H(t.HexValue).Op(I32Or).Set(7))
                    .Get(3).Get(7).H(t.Char).Get(4).I32(6).Op(I32Add).Set(4).Br(1))
                .Get(3)
                .Get(5).I32('b').Op(I32Eq).IfValue(I32, c => c.I32(8), c => c
                    .Get(5).I32('f').Op(I32Eq).IfValue(I32, d => d.I32(12), d => d
                        .Get(5).I32('n').Op(I32Eq).IfValue(I32, e => e.I32(10), e => e
                            .Get(5).I32('r').Op(I32Eq).IfValue(I32, f => f.I32(13), f => f
                                .Get(5).I32('t').Op(I32Eq).IfValue(I32, g => g.I32(9), g => g.Get(5))))))
                .H(t.Char).Get(4).I32(2).Op(I32Add).Set(4).Br(0))
            .Get(3).H(t.String).Set(0).Get(0).Len().Set(2)
            .For(4, 0, b => b.Get(2), b => b
                .Get(0).Get(4).StrGet().Tee(5).I32(0xD800).Op(I32Sub).I32(0x7FF).Op(I32LeU).If(c => c
                    .Get(5).I32(0xDBFF).Op(I32GtU).If(d => d.Fail(JsonBadItem))
                    .Get(0).Get(4).I32(1).Op(I32Add).Get(2).H(charAt).I32(0xDC00).Op(I32Sub).I32(0x3FF).Op(I32GtU).If(d => d.Fail(JsonBadItem))
                    .Get(4).I32(1).Op(I32Add).Set(4)))
            .Get(0),
            rec, I32, I32, I32, I32);
        // JsonInt(s, pos): a signed int32 JSON integer at pos as an int box; the end goes to the global cursor.
        var cursor = context.Objects!.AddGlobal(I64, 0);
        // n 2, negative 3, value 4, digits 5, c 6
        var jsonInt = Add(new[] { str, I32 }, AnyRef, a => a
            .Get(0).Len().Set(2)
            .Get(0).Get(1).Get(2).H(charAt).I32('-').Op(I32Eq).If(b => b.I32(1).Set(3).Get(1).I32(1).Op(I32Add).Set(1))
            .Get(0).Get(1).Get(2).H(charAt).I32('0').Op(I32Eq)
                .Get(0).Get(1).I32(1).Op(I32Add).Get(2).H(charAt).I32('0').Op(I32Sub).I32(9).Op(I32LeU).Op(I32And).If(b => b.Fail(JsonBadItem))
            .Loop(b => b
                .Get(0).Get(1).Get(2).H(charAt).I32('0').Op(I32Sub).Tee(6).I32(9).Op(I32GtU).BrIf(1)
                .Get(4).I64(10).Op(I64Mul).Get(6).Op(I64ExtendI32U).Op(I64Add).Tee(4).I64(2147483648L).Op(I64GtU).If(c => c.Fail(JsonBadItem))
                .Get(5).I32(1).Op(I32Add).Set(5).Get(1).I32(1).Op(I32Add).Set(1).Br(0))
            .Get(5).Op(I32Eqz).If(b => b.Fail(JsonBadItem))
            .Get(0).Get(1).Get(2).H(charAt).Set(6)
            .Raw(s => { var b = new Asm(s); IsAny(b, 6, '.', 'e', 'E').If(c => c.Fail(JsonBadItem)); })
            .Get(3).Op(I32Eqz).Get(4).I64(2147483647L).Op(I64GtU).Op(I32And).If(b => b.Fail(JsonBadItem))
            .Get(1).Op(I64ExtendI32U).GSet(cursor)
            .Get(3).IfValue(I64, b => b.I64(0).Get(4).Op(I64Sub), b => b.Get(4)).Gc(0x00, IntBoxType),
            I32, I32, I64, I32, I32);
        // Json(s, descriptor): the struct of the descriptor's fields, decoded from the JSON object.
        // values 2, pos 3, n 4, count 5, end 6, name 7, field 8, kind 9, k 10, f 11, length 12, value 13
        var json = Add(new[] { str, str }, AnyRef, a =>
        {
            Asm Expect(Asm b, char c) => b.Get(0).AsString().Get(3).Get(4).H(charAt).I32(c).Op(I32Ne).If(d => d.Fail(JsonBadItem));
            a.Get(1).I32(0).StrGet().Tee(5).Gc(0x07, RecordType).Set(2)
                .Get(0).Len().Set(4);
            a.Get(0).AsString().I32(0).H(jsonWs).Set(3);
            Expect(a, '{');
            a.Get(0).AsString().Get(3).I32(1).Op(I32Add).H(jsonWs).Set(3);
            a.Get(0).AsString().Get(3).Get(4).H(charAt).I32('}').Op(I32Eq).IfElse(b => b.Get(3).I32(1).Op(I32Add).Set(3), b => b.Loop(c =>
            {
                Expect(c, '"');
                c.Get(0).AsString().Get(3).H(jsonStringEnd).Set(6)
                    .Get(0).AsString().Get(3).I32(1).Op(I32Add).Get(6).I32(1).Op(I32Sub).H(jsonStringValue).Set(7)
                    .Get(0).AsString().Get(6).H(jsonWs).Set(3);
                Expect(c, ':');
                c.Get(0).AsString().Get(3).I32(1).Op(I32Add).H(jsonWs).Set(3)
                    .I32(-1).Set(8).I32(1).Set(10)
                    .For(11, 0, d => d.Get(5), d => d
                        .Get(1).Get(10).I32(1).Op(I32Add).StrGet().Set(12)
                        .Get(12).Get(7).Len().Op(I32Eq)
                            .IfValue(I32, e => e.Get(1).Get(7).Get(10).I32(2).Op(I32Add).H(t.MatchAt).Get(7).Len().Op(I32Eqz).Op(I32Or), e => e.I32(0))
                        .Get(12).Get(7).Len().Op(I32Eq).Op(I32And)
                        .If(e => e.Get(11).Set(8).Get(1).Get(10).StrGet().Set(9))
                        .Get(10).I32(2).Op(I32Add).Get(12).Op(I32Add).Set(10))
                    .Get(8).I32(0).Op(I32LtS).If(d => d.Fail(JsonBadItem))
                    .Get(2).Get(8).ArrayGet().Op(RefIsNull).Op(I32Eqz).If(d => d.Fail(JsonBadItem))
                    .Get(9).I32(JsonInt).Op(I32Eq).If(d => d.Get(0).AsString().Get(3).H(jsonInt).Set(13).GGet(cursor).Op(I32WrapI64).Set(3))
                    .Get(9).I32(JsonBool).Op(I32Eq).If(d => d
                        .Get(0).AsString().Lit(context, "true").Get(3).H(t.MatchAt).IfElse(
                            e => e.I32(1).Int31().Set(13).Get(3).I32(4).Op(I32Add).Set(3),
                            e => e.Get(0).AsString().Lit(context, "false").Get(3).H(t.MatchAt).IfElse(
                                f => f.I32(0).Int31().Set(13).Get(3).I32(5).Op(I32Add).Set(3),
                                f => f.Fail(JsonBadItem))));
                c.Get(9).I32(JsonString).Op(I32Eq).If(d =>
                {
                    Expect(d, '"');
                    d.Get(0).AsString().Get(3).H(jsonStringEnd).Set(6)
                        .Get(0).AsString().Get(3).I32(1).Op(I32Add).Get(6).I32(1).Op(I32Sub).H(jsonStringValue).Set(13)
                        .Get(6).Set(3);
                });
                c.Get(2).Get(8).Get(13).ArraySet()
                    .Get(0).AsString().Get(3).H(jsonWs).Set(3)
                    .Get(0).AsString().Get(3).Get(4).H(charAt).I32(',').Op(I32Eq)
                        .If(d => d.Get(0).AsString().Get(3).I32(1).Op(I32Add).H(jsonWs).Set(3).Br(1));
                Expect(c, '}');
                c.Get(3).I32(1).Op(I32Add).Set(3);
            }));
            a.Get(0).AsString().Get(3).H(jsonWs).Get(4).Op(I32Ne).If(b => b.Fail(JsonBadItem))
                .For(11, 0, b => b.Get(5), b => b.Get(2).Get(11).ArrayGet().Op(RefIsNull).If(c => c.Fail(JsonBadItem)))
                .Get(2);
        }, rec, I32, I32, I32, I32, str, I32, I32, I32, I32, I32, AnyRef);
        return (csvEncode, csvDecode, parseStr, json);
    }
}
