using Aloe.CommonLib;
using Aloe.CommonLib.Constants;

namespace Aloe.Aloe2Wasm;

/// <summary>
/// Decision 0093 (W16 part 4): number_format in direct WASM, decimal.ToString(format, CultureInfo.InvariantCulture).
/// The decimal becomes .NET's NumberBuffer (its digits, scale and sign, from the invariant string), then follows
/// Number.Formatting: RoundNumber (half away from zero), the standard formats C, E, F, G, N, P and R, and the custom
/// format walk of NumberToStringFormat. The compiler reads the constant format: a standard specifier becomes its letter
/// and precision; a custom format keeps its text and the section analysis that depends only on the format. A format
/// .NET rejects (FormatException) fails every value, like the VM. The model was checked against .NET on 178,770
/// value/format pairs before it was written here.
/// </summary>
public sealed partial class AloeWasmCompiler
{
    private static readonly Failure NumberFormatBad = new("VmException", "Invalid number_format spec.");
    private const int NfInvalid = 0, NfStandard = 1, NfCustom = 2, NfHeader = 25, NfOffset = 0x4000;

    /// <summary>The descriptor of a number_format spec (see the class summary).</summary>
    private static string NumberFormatDescriptor(string format)
    {
        var nul = format.IndexOf('\0');
        var f = nul >= 0 ? format[..nul] : format;
        if (f.Length == 0) return new string(new[] { (char)NfStandard, 'G', (char)0xFFFF, (char)0xFFFF });
        if (char.IsAsciiLetter(f[0]))
        {
            int n = 0, i = 1;
            while (i < f.Length && char.IsAsciiDigit(f[i]))
            {
                if (n >= 100_000_000) return ((char)NfInvalid).ToString();
                n = n * 10 + f[i++] - '0';
            }
            if (i >= f.Length)
            {
                if ("CEFGNPR".IndexOf(char.ToUpperInvariant(f[0])) < 0) return ((char)NfInvalid).ToString();
                var precision = f.Length == 1 ? -1 : n;
                return new string(new[] { (char)NfStandard, f[0], (char)(precision & 0xFFFF), (char)((precision >> 16) & 0xFFFF) });
            }
        }
        if (f.Length > 4000) throw new NotSupportedException("Direct WASM supports custom number_format specs of at most 4000 characters.");
        int FindSection(int section)
        {
            if (section == 0) return 0;
            var src = 0;
            while (true)
            {
                if (src >= f.Length) return 0;
                var ch = f[src++];
                switch (ch)
                {
                    case '\'' or '"': while (src < f.Length && f[src++] != ch) { } break;
                    case '\\': if (src < f.Length) src++; break;
                    case ';':
                        if (--section != 0) break;
                        return src < f.Length && f[src] != ';' ? src : 0;
                }
            }
        }
        var descriptor = new System.Text.StringBuilder().Append((char)NfCustom);
        var starts = new[] { 0, FindSection(1), FindSection(2) };
        foreach (var start in starts) descriptor.Append((char)start);
        foreach (var start in starts)
        {
            int digitCount = 0, decimalPos = -1, firstDigit = int.MaxValue, lastDigit = 0, scaleAdjust = 0, thousandPos = -1, thousandCount = 0;
            bool scientific = false, thousandSeps = false;
            var src = start;
            char ch;
            while (src < f.Length && (ch = f[src++]) != ';')
            {
                switch (ch)
                {
                    case '#': digitCount++; break;
                    case '0': if (firstDigit == int.MaxValue) firstDigit = digitCount; digitCount++; lastDigit = digitCount; break;
                    case '.': if (decimalPos < 0) decimalPos = digitCount; break;
                    case ',':
                        if (digitCount > 0 && decimalPos < 0)
                        {
                            if (thousandPos >= 0)
                            {
                                if (thousandPos == digitCount) { thousandCount++; break; }
                                thousandSeps = true;
                            }
                            thousandPos = digitCount;
                            thousandCount = 1;
                        }
                        break;
                    case '%': scaleAdjust += 2; break;
                    case '‰': scaleAdjust += 3; break;
                    case '\'' or '"': while (src < f.Length && f[src++] != ch) { } break;
                    case '\\': if (src < f.Length) src++; break;
                    case 'E' or 'e':
                        if (src < f.Length && f[src] == '0' || src + 1 < f.Length && f[src] is '+' or '-' && f[src + 1] == '0')
                        {
                            while (++src < f.Length && f[src] == '0') { }
                            scientific = true;
                        }
                        break;
                }
            }
            if (decimalPos < 0) decimalPos = digitCount;
            if (thousandPos >= 0)
            {
                if (thousandPos == decimalPos) scaleAdjust -= thousandCount * 3;
                else thousandSeps = true;
            }
            firstDigit = firstDigit < decimalPos ? decimalPos - firstDigit : 0;
            lastDigit = lastDigit > decimalPos ? decimalPos - lastDigit : 0;
            foreach (var value in new[] { digitCount, decimalPos, firstDigit, lastDigit, scientific ? 1 : 0, thousandSeps ? 1 : 0, scaleAdjust })
                descriptor.Append((char)(value + NfOffset));
        }
        return descriptor.Append(f).ToString();
    }

    /// <summary>Adds NumberFormat(value, descriptor) and returns it.</summary>
    private static int AddNumberFormatHelper(ExceptionContext context, Func<int[], int?, Action<Asm>, int[], int> add, TextHelpers t)
    {
        if (context.Decimals < 0) throw new NotSupportedException("Direct WASM number_format requires decimal support.");
        var rec = NullableReference(RecordType);
        var str = NullableReference(StringType);
        int Add(int[] parameters, int? result, Action<Asm> body, params int[] locals) => add(parameters, result, body, locals);
        const byte I32DivS = 0x6D, I32RemS = 0x6F;

        // AppendExponent(b, value, ch, minDigits, positiveSign): FormatExponent. p 5, count 6
        var appendExponent = Add(new[] { rec, I32, I32, I32, I32 }, null, a => a
            .Get(0).Get(2).H(t.Char)
            .Get(1).I32(0).Op(I32LtS).IfElse(
                b => b.Get(0).I32('-').H(t.Char).I32(0).Get(1).Op(I32Sub).Set(1),
                b => b.Get(4).If(c => c.Get(0).I32('+').H(t.Char)))
            .I32(1).Set(5).I32(1).Set(6)
            .Loop(b => b
                .Get(5).Get(1).I32(10).Op(I32DivS).Op(I32GtS).BrIf(1)
                .Get(5).I32(10).Op(I32Mul).Set(5).Get(6).I32(1).Op(I32Add).Set(6).Br(0))
            .Loop(b => b
                .Get(6).Get(3).Op(I32GeS).BrIf(1)
                .Get(0).I32('0').H(t.Char).Get(6).I32(1).Op(I32Add).Set(6).Br(0))
            .Loop(b => b
                .Get(5).Op(I32Eqz).BrIf(1)
                .Get(0).Get(1).Get(5).Op(I32DivS).I32('0').Op(I32Add).H(t.Char)
                .Get(1).Get(5).Op(I32RemS).Set(1).Get(5).I32(10).Op(I32DivS).Set(5).Br(0)),
            I32, I32);

        // NumberFormat(value, descriptor)
        const int S = 2, D = 3, Nd = 4, Scale = 5, Neg = 6, B = 7, I = 8, T = 9, Prec = 10, L = 11, Cur = 12, DigPos = 13, Src = 14,
            Ch = 15, Adjust = 16, NextSep = 17, Start = 18, DigitCount = 19, DecimalPos = 20, FirstDigit = 21, LastDigit = 22,
            Scientific = 23, ThousandSeps = 24, ScaleAdjust = 25, DecimalWritten = 26, FLen = 27, Positive = 28, K = 29, Slot = 30,
            NoRound = 31, Frac = 32, Z = 33, C = 34;
        return Add(new[] { AnyRef, str }, str, a =>
        {
            Asm Char(Asm b, char c) => b.Get(B).I32(c).H(t.Char);
            Asm Desc(Asm b, Action<Asm> index) { b.Get(1); index(b); return b.StrGet(); }
            Asm Fmt(Asm b, Action<Asm> index) => Desc(b, x => { index(x); x.I32(NfHeader).Op(I32Add); });
            // cur < nd ? d[cur++] : fallback
            Asm Next(Asm b, Action<Asm> fallback) => b.Get(Cur).Get(Nd).Op(I32LtS).IfValue(I32,
                x => x.Get(D).Get(Cur).StrGet().Get(Cur).I32(1).Op(I32Add).Set(Cur), fallback);
            Asm AppendNext(Asm b) { b.Get(B); Next(b, x => x.I32('0')); return b.H(t.Char); }
            // RoundNumber(number, pos) for a non-floating number
            Asm Round(Asm b, Action<Asm> pos)
            {
                pos(b); b.Set(T)
                    .Get(T).Get(Nd).Get(T).Get(Nd).Op(I32LtS).Op(0x1B).Set(I)
                    .Get(I).I32(0).Op(I32LtS).If(x => x.I32(0).Set(I))
                    .Get(I).Get(T).Op(I32Eq).Get(I).Get(Nd).Op(I32LtS).Op(I32And)
                    .IfValue(I32, x => x.Get(D).Get(I).StrGet().I32('5').Op(I32GeS), x => x.I32(0))
                    .IfElse(
                        x => x
                            .Loop(y => y
                                .Get(I).Op(I32Eqz).BrIf(1)
                                .Get(D).Get(I).I32(1).Op(I32Sub).StrGet().I32('9').Op(I32Ne).BrIf(1)
                                .Get(I).I32(1).Op(I32Sub).Set(I).Br(0))
                            .Get(I).IfElse(
                                y => y.Get(D).Get(I).I32(1).Op(I32Sub).Get(D).Get(I).I32(1).Op(I32Sub).StrGet().I32(1).Op(I32Add).StrSet(),
                                y => y.Get(Scale).I32(1).Op(I32Add).Set(Scale).Get(D).I32(0).I32('1').StrSet().I32(1).Set(I)),
                        x => x.Loop(y => y
                            .Get(I).Op(I32Eqz).BrIf(1)
                            .Get(D).Get(I).I32(1).Op(I32Sub).StrGet().I32('0').Op(I32Ne).BrIf(1)
                            .Get(I).I32(1).Op(I32Sub).Set(I).Br(0)))
                    .Get(I).Op(I32Eqz).If(x => x.I32(0).Set(Neg).I32(0).Set(Scale))
                    .Get(I).Set(Nd);
                return b;
            }
            // FormatFixed(number, prec) with or without groups of three
            Asm Fixed(Asm b, bool grouped)
            {
                b.Get(Scale).Set(DigPos)
                    .Get(DigPos).I32(0).Op(I32GtS).IfElse(
                        x => x.For(K, 0, y => y.Get(DigPos), y =>
                        {
                            AppendNext(y);
                            if (grouped)
                                y.Get(DigPos).I32(1).Op(I32Sub).Get(K).Op(I32Sub).Tee(T).I32(0).Op(I32GtS)
                                    .Get(T).I32(3).Op(I32RemS).Op(I32Eqz).Op(I32And).If(z => Char(z, ','));
                        }),
                        x => Char(x, '0'))
                    .Get(Prec).I32(0).Op(I32GtS).If(x =>
                    {
                        Char(x, '.');
                        x.Get(DigPos).I32(0).Op(I32LtS).If(y => y
                            .I32(0).Get(DigPos).Op(I32Sub).Tee(T).Get(Prec).Get(T).Get(Prec).Op(I32LtS).Op(0x1B).Set(T)
                            .For(K, 0, z => z.Get(T), z => Char(z, '0'))
                            .Get(Prec).Get(T).Op(I32Sub).Set(Prec));
                        x.Loop(y =>
                        {
                            y.Get(Prec).I32(0).Op(I32LeS).BrIf(1);
                            AppendNext(y);
                            y.Get(Prec).I32(1).Op(I32Sub).Set(Prec).Br(0);
                        });
                    });
                return b;
            }
            Asm SignIfNegative(Asm b) => b.Get(Neg).If(x => Char(x, '-'));
            Asm DefaultPrecision(Asm b, int value) => b.Get(Prec).I32(0).Op(I32LtS).If(x => x.I32(value).Set(Prec));
            Asm Done(Asm b) => b.Get(B).H(t.String).Return();

            // the NumberBuffer of the decimal: digits without leading zeros, scale and sign
            a.Get(0).Gc(0x17, DecimalType).Call(DecToString).Set(S)
                .Get(S).Len().I32(1).Op(I32Add).NewStr().Set(D)
                .Get(S).I32(0).StrGet().I32('-').Op(I32Eq).Set(Neg)
                .For(I, 0, b => b.Get(S).Len(), b => b
                    .Get(S).Get(I).StrGet().Tee(C).I32('.').Op(I32Eq).IfElse(
                        x => x.I32(1).Set(T),
                        x => x.Get(C).I32('-').Op(I32Ne).If(y => y
                            .Get(D).Get(Nd).Get(C).StrSet().Get(Nd).I32(1).Op(I32Add).Set(Nd)
                            .Get(Frac).Get(T).Op(I32Add).Set(Frac))))
                .Loop(b => b
                    .Get(Z).Get(Nd).Op(I32GeS).BrIf(1)
                    .Get(D).Get(Z).StrGet().I32('0').Op(I32Ne).BrIf(1)
                    .Get(Z).I32(1).Op(I32Add).Set(Z).Br(0))
                .Get(Z).If(b => b.Get(D).I32(0).Get(D).Get(Z).Get(Nd).Get(Z).Op(I32Sub).CopyStr())
                .Get(Nd).Get(Z).Op(I32Sub).Tee(Nd).Get(Frac).Op(I32Sub).Set(Scale)
                .H(t.New).Set(B);
            Desc(a, b => b.I32(0)).I32(NfInvalid).Op(I32Eq).If(b => b.Fail(NumberFormatBad));

            // ---- standard formats ----
            Desc(a, b => b.I32(0)).I32(NfStandard).Op(I32Eq).If(b =>
            {
                Desc(b, x => x.I32(1)).Set(L);
                Desc(b, x => x.I32(2)); Desc(b, x => x.I32(3)).I32(16).Op(I32Shl).Op(I32Or).Set(Prec);
                void When(Asm x, char upper, Action<Asm> body) => x.Get(L).I32(~0x20).Op(I32And).I32(upper).Op(I32Eq).If(y => { body(y); Done(y); });
                When(b, 'C', x =>
                {
                    DefaultPrecision(x, 2); Round(x, y => y.Get(Scale).Get(Prec).Op(I32Add));
                    x.Get(Neg).IfElse(y => { Char(y, '('); Char(y, '¤'); }, y => Char(y, '¤'));
                    Fixed(x, true); x.Get(Neg).If(y => Char(y, ')'));
                });
                When(b, 'F', x => { DefaultPrecision(x, 2); Round(x, y => y.Get(Scale).Get(Prec).Op(I32Add)); SignIfNegative(x); Fixed(x, false); });
                When(b, 'N', x => { DefaultPrecision(x, 2); Round(x, y => y.Get(Scale).Get(Prec).Op(I32Add)); SignIfNegative(x); Fixed(x, true); });
                When(b, 'P', x =>
                {
                    DefaultPrecision(x, 2); x.Get(Scale).I32(2).Op(I32Add).Set(Scale);
                    Round(x, y => y.Get(Scale).Get(Prec).Op(I32Add)); SignIfNegative(x); Fixed(x, true); Char(x, ' '); Char(x, '%');
                });
                When(b, 'E', x =>
                {
                    DefaultPrecision(x, 6); x.Get(Prec).I32(1).Op(I32Add).Set(Prec);
                    Round(x, y => y.Get(Prec)); SignIfNegative(x);
                    AppendNext(x);
                    x.Get(Prec).I32(1).Op(I32Ne).If(y => Char(y, '.'))
                        .Loop(y =>
                        {
                            y.Get(Prec).I32(1).Op(I32Sub).Tee(Prec).I32(0).Op(I32LeS).BrIf(1);
                            AppendNext(y); y.Br(0);
                        })
                        .Get(B).Get(Nd).IfValue(I32, y => y.Get(Scale).I32(1).Op(I32Sub), y => y.I32(0)).Get(L).I32(3).I32(1).H(appendExponent);
                });
                // G and R (decimal: no precision keeps the digits as they are, trailing zeros included)
                b.Get(Prec).I32(1).Op(I32LtS).If(x => x.Get(Prec).I32(-1).Op(I32Eq).IfElse(y => y.I32(1).Set(NoRound), y => y.Get(Nd).Set(Prec)));
                b.Get(NoRound).Op(I32Eqz).If(x => Round(x, y => y.Get(Prec)));
                b.Get(Neg).Get(Nd).I32(0).Op(I32GtS).Op(I32And).If(x => Char(x, '-'));
                b.Get(Scale).Set(DigPos)
                    .Get(NoRound).Op(I32Eqz).Get(DigPos).Get(Prec).Op(I32GtS).Get(DigPos).I32(-3).Op(I32LtS).Op(I32Or).Op(I32And)
                    .If(x => x.I32(1).Set(DigPos).I32(1).Set(Scientific))
                    .Get(DigPos).I32(0).Op(I32GtS).IfElse(
                        x => x.Loop(y =>
                        {
                            AppendNext(y);
                            y.Get(DigPos).I32(1).Op(I32Sub).Tee(DigPos).I32(0).Op(I32GtS).BrIf(0);
                        }),
                        x => Char(x, '0'))
                    .Get(Cur).Get(Nd).Op(I32LtS).Get(DigPos).I32(0).Op(I32LtS).Op(I32Or).If(x =>
                    {
                        Char(x, '.');
                        x.Loop(y => { y.Get(DigPos).I32(0).Op(I32GeS).BrIf(1); Char(y, '0'); y.Get(DigPos).I32(1).Op(I32Add).Set(DigPos).Br(0); })
                            .Loop(y => { y.Get(Cur).Get(Nd).Op(I32GeS).BrIf(1); AppendNext(y); y.Br(0); });
                    })
                    .Get(Scientific).If(x => x
                        .Get(B).Get(Scale).I32(1).Op(I32Sub).Get(L).I32(0x20).Op(I32And).IfValue(I32, y => y.I32('e'), y => y.I32('E'))
                        .I32(2).I32(1).H(appendExponent));
                Done(b);
            });

            // ---- custom formats: NumberToStringFormat ----
            void LoadSection(Asm b)
            {
                var fields = new[] { DigitCount, DecimalPos, FirstDigit, LastDigit, Scientific, ThousandSeps, ScaleAdjust };
                for (var field = 0; field < fields.Length; field++)
                    Desc(b, x => x.Get(Slot).I32(7).Op(I32Mul).I32(4 + field).Op(I32Add)).I32(NfOffset).Op(I32Sub).Set(fields[field]);
            }
            a.Get(1).Len().I32(NfHeader).Op(I32Sub).Set(FLen)
                .Get(Nd).Op(I32Eqz).IfValue(I32, b => b.I32(2), b => b.Get(Neg)).Set(Slot);
            Desc(a, b => b.Get(Slot).I32(1).Op(I32Add)).Set(Start);
            a.Loop(b =>
            {
                LoadSection(b);
                b.Get(Nd).IfElse(x =>
                {
                    x.Get(Scale).Get(ScaleAdjust).Op(I32Add).Set(Scale);
                    Round(x, y => y.Get(Scientific).IfValue(I32, z => z.Get(DigitCount),
                        z => z.Get(Scale).Get(DigitCount).Op(I32Add).Get(DecimalPos).Op(I32Sub)));
                    x.Get(Nd).Op(I32Eqz).If(y =>
                    {
                        Desc(y, z => z.I32(3)).Get(Start).Op(I32Ne).If(z =>
                        {
                            Desc(z, w => w.I32(3)).Set(Start);
                            z.I32(2).Set(Slot).Br(3);
                        });
                    });
                }, x => x.I32(0).Set(Neg).I32(0).Set(Scale));
            });
            a.Get(Scientific).IfElse(
                b => b.Get(DecimalPos).Set(DigPos),
                b => b.Get(Scale).Get(DecimalPos).Get(Scale).Get(DecimalPos).Op(I32GtS).Op(0x1B).Set(DigPos)
                    .Get(Scale).Get(DecimalPos).Op(I32Sub).Set(Adjust))
                .Get(ThousandSeps).If(b => b
                    .Get(DigPos).Get(Adjust).I32(0).Get(Adjust).I32(0).Op(I32LtS).Op(0x1B).Op(I32Add).Set(T)
                    .Get(FirstDigit).Get(T).Get(FirstDigit).Get(T).Op(I32GtS).Op(0x1B).Tee(T).I32(0).Op(I32GtS)
                    .If(c => c.Get(T).I32(1).Op(I32Sub).I32(3).Op(I32DivS).I32(3).Op(I32Mul).Set(NextSep)))
                .Get(Neg).Get(Start).Op(I32Eqz).Op(I32And).Get(Scale).I32(0).Op(I32Ne).Op(I32And).If(b => Char(b, '-'));
            // a separator after the digit when its position is the next group boundary
            Asm Separator(Asm b) => b.Get(ThousandSeps).Get(NextSep).I32(0).Op(I32GtS).Op(I32And)
                .Get(DigPos).Get(NextSep).I32(1).Op(I32Add).Op(I32Eq).Op(I32And)
                .If(x => { Char(x, ','); x.Get(NextSep).I32(3).Op(I32Sub).Set(NextSep); });
            Asm FmtAt(Asm b, int local, int delta) => Fmt(b, x => x.Get(local).I32(delta).Op(I32Add));
            Asm Is(Asm b, params char[] chars)
            {
                b.I32(0);
                foreach (var c in chars) b.Get(Ch).I32(c).Op(I32Eq).Op(I32Or);
                return b;
            }
            a.Get(Start).Set(Src).Loop(b =>
            {
                b.Get(Src).Get(FLen).Op(I32GeS).BrIf(1);
                FmtAt(b, Src, 0).Set(Ch).Get(Src).I32(1).Op(I32Add).Set(Src)
                    .Get(Ch).I32(';').Op(I32Eq).BrIf(1);
                b.Get(Adjust).I32(0).Op(I32GtS); Is(b, '#', '0', '.').Op(I32And).If(x => x.Loop(y =>
                {
                    y.Get(Adjust).I32(0).Op(I32LeS).BrIf(1);
                    AppendNext(y); Separator(y);
                    y.Get(DigPos).I32(1).Op(I32Sub).Set(DigPos).Get(Adjust).I32(1).Op(I32Sub).Set(Adjust).Br(0);
                }));
                // each case ends with Br(1) inside its If: the next format character
                Is(b, '#', '0').If(x =>
                {
                    x.Get(Adjust).I32(0).Op(I32LtS).IfValue(I32,
                        y => y.Get(Adjust).I32(1).Op(I32Add).Set(Adjust).Get(DigPos).Get(FirstDigit).Op(I32LeS).IfValue(I32, z => z.I32('0'), z => z.I32(0)),
                        y => Next(y, z => z.Get(DigPos).Get(LastDigit).Op(I32GtS).IfValue(I32, w => w.I32('0'), w => w.I32(0))))
                        .Tee(C).If(y => { y.Get(B).Get(C).H(t.Char); Separator(y); });
                    x.Get(DigPos).I32(1).Op(I32Sub).Set(DigPos).Br(1);
                });
                b.Get(Ch).I32('.').Op(I32Eq).If(x => x
                    .Get(DigPos).Op(I32Eqz).Get(DecimalWritten).Op(I32Eqz).Op(I32And)
                    .Get(LastDigit).I32(0).Op(I32LtS).Get(DecimalPos).Get(DigitCount).Op(I32LtS).Get(Cur).Get(Nd).Op(I32LtS).Op(I32And).Op(I32Or)
                    .Op(I32And).If(y => { Char(y, '.'); y.I32(1).Set(DecimalWritten); })
                    .Br(1));
                b.Get(Ch).I32(',').Op(I32Eq).BrIf(0);
                Is(b, '\'', '"').If(x => x
                    .Loop(y => y
                        .Get(Src).Get(FLen).Op(I32GeS).BrIf(1)
                        .Raw(s => FmtAt(new Asm(s), Src, 0)).Get(Ch).Op(I32Eq).BrIf(1)
                        .Get(B).Raw(s => FmtAt(new Asm(s), Src, 0)).H(t.Char).Get(Src).I32(1).Op(I32Add).Set(Src).Br(0))
                    .Get(Src).Get(FLen).Op(I32LtS).If(y => y.Get(Src).I32(1).Op(I32Add).Set(Src))
                    .Br(1));
                b.Get(Ch).I32('\\').Op(I32Eq).If(x => x
                    .Get(Src).Get(FLen).Op(I32LtS).If(y => y.Get(B).Raw(s => FmtAt(new Asm(s), Src, 0)).H(t.Char).Get(Src).I32(1).Op(I32Add).Set(Src))
                    .Br(1));
                Asm FmtIs(Asm x, int delta, char c) => x.Get(Src).I32(delta).Op(I32Add).Get(FLen).Op(I32LtS)
                    .IfValue(I32, y => FmtAt(y, Src, delta).I32(c).Op(I32Eq), y => y.I32(0));
                Is(b, 'E', 'e').If(x =>
                {
                    x.Get(Scientific).IfElse(y =>
                    {
                        y.I32(0).Set(Positive).I32(0).Set(K);
                        FmtIs(y, 0, '0').IfElse(z => z.I32(1).Set(K), z =>
                        {
                            FmtIs(z, 0, '+'); FmtIs(z, 1, '0').Op(I32And).IfElse(w => w.I32(1).Set(Positive), w =>
                            {
                                FmtIs(w, 0, '-'); FmtIs(w, 1, '0').Op(I32And).Op(I32Eqz).If(v => v.Get(B).Get(Ch).H(t.Char).Br(5));
                            });
                        });
                        y.Loop(z =>
                        {
                            z.Get(Src).I32(1).Op(I32Add).Tee(Src).Get(FLen).Op(I32GeS).BrIf(1);
                            FmtAt(z, Src, 0).I32('0').Op(I32Ne).BrIf(1);
                            z.Get(K).I32(1).Op(I32Add).Set(K).Br(0);
                        });
                        y.Get(K).I32(10).Op(I32GtS).If(z => z.I32(10).Set(K))
                            .Get(B).Get(Nd).IfValue(I32, z => z.Get(Scale).Get(DecimalPos).Op(I32Sub), z => z.I32(0))
                            .Get(Ch).Get(K).Get(Positive).H(appendExponent)
                            .I32(0).Set(Scientific);
                    }, y =>
                    {
                        y.Get(B).Get(Ch).H(t.Char);
                        y.Get(Src).Get(FLen).Op(I32LtS).If(z =>
                        {
                            FmtIs(z, 0, '+'); FmtIs(z, 0, '-').Op(I32Or).If(w => w.Get(B).Raw(s => FmtAt(new Asm(s), Src, 0)).H(t.Char).Get(Src).I32(1).Op(I32Add).Set(Src));
                            z.Loop(w =>
                            {
                                FmtIs(w, 0, '0').Op(I32Eqz).BrIf(1);
                                w.Get(B).I32('0').H(t.Char).Get(Src).I32(1).Op(I32Add).Set(Src).Br(0);
                            });
                        });
                    });
                    x.Br(1);
                });
                b.Get(B).Get(Ch).H(t.Char).Br(0);
            });
            a.Get(B).H(t.String).Set(S)
                .Get(Neg).Get(Start).Op(I32Eqz).Op(I32And).Get(Scale).Op(I32Eqz).Op(I32And).Get(S).Len().I32(0).Op(I32GtS).Op(I32And)
                .If(b => b.H(t.New).Set(B).Get(B).I32('-').H(t.Char).Get(B).Get(S).H(t.Str).Get(B).H(t.String).Set(S))
                .Get(S);
        }, new[] { str, str, I32, I32, I32, rec }.Concat(Enumerable.Repeat(I32, 27)).ToArray());
    }
}
