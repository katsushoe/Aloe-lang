using System.Text;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>The source cannot be formatted; the message names the line and column.</summary>
public sealed class AloeFormatException : Exception
{
    public AloeFormatException(string message) : base(message) { }

    internal AloeFormatException(string message, AloeToken token) : base($"{message} ({token.Location})")
    {
        Description = message;
        Token = token;
    }

    internal string? Description { get; }
    internal AloeToken? Token { get; }
}

/// <summary>
/// Decision 0110: formats Aloe source. It changes indentation, spaces inside a line, trailing spaces and blank lines only;
/// the line breaks, the tokens and the comments of the source stay. It reads tokens, not syntax trees, so a source with
/// type errors can be formatted, but brackets must match and strings and comments must be closed.
/// </summary>
public static class AloeFormatter
{
    private const int IndentWidth = 4;

    public static string Format(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var bom = source.StartsWith('\uFEFF');
        var text = bom ? source[1..] : source;
        var newLine = text.IndexOf('\n') is > 0 and var first && text[first - 1] == '\r' ? "\r\n" : "\n";
        var items = Scan(text);
        var formatted = new Writer(items).Write();
        RequireSameContent(items, Scan(formatted));
        if (newLine != "\n") formatted = formatted.Replace("\n", newLine);
        return bom ? '\uFEFF' + formatted : formatted;
    }

    /// <summary>The first unmatched bracket, unclosed literal or invalid character; null when there is none (decision 0111).</summary>
    internal static AloeFormatException? FindStructureError(string source)
    {
        try
        {
            Scan(source.StartsWith('\uFEFF') ? source[1..] : source);
            return null;
        }
        catch (AloeFormatException error)
        {
            return error.Token == null ? null : error;
        }
    }

    /// <summary>A token, or a comment (<see cref="Token"/> is null), with the white space before it.</summary>
    private sealed record Item(AloeToken? Token, string Text, int NewLines, string Gap)
    {
        public bool IsLineComment => Token == null && Text.StartsWith("//", StringComparison.Ordinal);
        public TokenKind? Kind => Token?.Kind;
        public bool HadSpace => NewLines > 0 || Gap.Length > 0;
    }

    private static List<Item> Scan(string text)
    {
        var items = new List<Item>();
        var brackets = new Stack<AloeToken>();
        var end = 0;
        foreach (var token in AloeLexer.Parse(text))
        {
            ScanComments(text, end, token, items, out var newLines, out var gap);
            if (token.Kind == TokenKind.EndOfFile) break;
            RequireValid(token, brackets);
            items.Add(new Item(token, token.Lexeme, newLines, gap));
            end = token.Position + token.Lexeme.Length;
        }
        if (brackets.TryPeek(out var open))
            throw new AloeFormatException($"'{open.Lexeme}' is not closed.", open);
        return items;
    }

    private static void ScanComments(string text, int position, AloeToken next, List<Item> items, out int newLines, out string gap)
    {
        newLines = 0;
        var gapStart = position;
        while (position < next.Position)
        {
            if (text[position] != '/')
            {
                if (text[position++] != '\n') continue;
                newLines++;
                gapStart = position;
                continue;
            }
            int end;
            var line = text[position + 1] == '/';
            if (line)
            {
                end = text.IndexOf('\n', position);
                if (end < 0) end = text.Length;
            }
            else
            {
                end = text.IndexOf("*/", position + 2, StringComparison.Ordinal) + 2;
                if (end < 2) throw new AloeFormatException("A block comment is not closed.");
            }
            var comment = text[position..end].Replace("\r\n", "\n");
            items.Add(new Item(null, line ? comment.TrimEnd() : comment, newLines, text[gapStart..position]));
            newLines = 0;
            gapStart = position = end;
        }
        gap = text[gapStart..next.Position];
    }

    internal const string UnclosedLiteral = "A string or character literal is not closed.";

    private static void RequireValid(AloeToken token, Stack<AloeToken> brackets)
    {
        switch (token.Kind)
        {
            case TokenKind.StringLiteral or TokenKind.CharLiteral when !IsClosed(token):
                throw new AloeFormatException(UnclosedLiteral, token);
            case TokenKind.Identifier when !char.IsAsciiLetter(token.Lexeme[0]) && token.Lexeme[0] != '_':
                throw new AloeFormatException($"Unexpected character '{token.Lexeme}'.", token);
            case TokenKind.LParen or TokenKind.LBrace or TokenKind.LBracket:
                brackets.Push(token);
                break;
            case TokenKind.RParen or TokenKind.RBrace or TokenKind.RBracket:
                if (!brackets.TryPop(out var open) || open.Kind != Opener(token.Kind))
                    throw new AloeFormatException($"'{token.Lexeme}' has no matching opening bracket.", token);
                break;
        }
    }

    internal static bool IsClosed(AloeToken token)
    {
        var text = token.Lexeme;
        if (token.Kind == TokenKind.CharLiteral)
            return text.Length == (text.Length > 1 && text[1] == '\\' ? 4 : 3) && text[^1] == '\'' && !text.Contains('\n');
        for (var i = 1; i < text.Length; i++)
        {
            if (text[i] == '\n') return false;
            if (text[i] == '\\') { i++; if (i < text.Length && text[i] == '\n') return false; }
            else if (text[i] == '"') return true;
        }
        return false;
    }

    private static TokenKind Opener(TokenKind closer) => closer switch
    {
        TokenKind.RParen => TokenKind.LParen,
        TokenKind.RBrace => TokenKind.LBrace,
        _ => TokenKind.LBracket
    };

    // The last guard: whatever the spacing rules do, a changed program or a lost comment is never returned.
    private static void RequireSameContent(List<Item> before, List<Item> after)
    {
        var same = before.Count == after.Count;
        for (var i = 0; same && i < before.Count; i++)
            same = before[i].Kind == after[i].Kind && before[i].Text == after[i].Text;
        if (!same) throw new AloeFormatException("Internal error: formatting would change the program. The source was not changed.");
    }

    private sealed class Writer
    {
        private static readonly HashSet<string> BodyStarters = new(StringComparer.Ordinal)
        {
            "abstract", "async", "bitfield", "catch", "class", "construct", "do", "else", "enum", "exception", "extern", "filter",
            "finally", "for", "foreach", "function", "get", "guarded", "if", "interface", "internal", "lock", "method", "namespace",
            "override", "own", "private", "property", "protected", "public", "sealed", "set", "static", "struct", "switch", "task",
            "trait", "try", "virtual", "while", "with"
        };

        /// <summary>An open bracket (or the file) and the statement being read directly inside it.</summary>
        private sealed class Frame
        {
            public TokenKind? Bracket { get; init; }
            /// <summary>The indentation of its closing bracket when that starts a line.</summary>
            public int Indent { get; init; }
            /// <summary>The indentation of a statement or an element directly inside.</summary>
            public int Inner => Bracket == null ? 0 : Indent + 1;
            /// <summary>{1, 2}: a set literal, written without inner spaces.</summary>
            public bool IsSet { get; init; }
            public bool CommaEndsStatement { get; init; }
            public bool IsSwitchStage { get; init; }
            public string? FirstWord { get; set; }
            public bool HasAssignment { get; set; }
            public int Conditionals { get; set; }

            public void EndStatement()
            {
                FirstWord = null;
                HasAssignment = false;
                Conditionals = 0;
            }
        }

        private readonly List<Item> _items;
        private readonly HashSet<int> _genericBrackets = new();
        private readonly HashSet<int> _wordsBeforeParen = new();
        private readonly HashSet<int> _spacedColons = new();
        private readonly HashSet<int> _setBraces = new();
        private readonly HashSet<int> _unary = new();
        private readonly Stack<Frame> _frames = new();
        private readonly StringBuilder _output = new();

        public Writer(List<Item> items) => _items = items;

        private Frame Current => _frames.Peek();

        private Item? At(int index) => index >= 0 && index < _items.Count ? _items[index] : null;

        private int PreviousToken(int index)
        {
            do index--; while (index >= 0 && _items[index].Token == null);
            return index;
        }

        private int NextToken(int index)
        {
            do index++; while (index < _items.Count && _items[index].Token == null);
            return index;
        }

        public string Write()
        {
            _frames.Push(new Frame());
            var baseIndent = 0;
            for (var i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                var closes = item.Kind is TokenKind.RParen or TokenKind.RBrace or TokenKind.RBracket;
                Classify(i);
                if (i == 0 || item.NewLines > 0)
                {
                    baseIndent = LineIndent(i, closes);
                    if (i > 0) _output.Append(NeedsBlankLine(i, closes) ? "\n\n" : "\n");
                    _output.Append(' ', baseIndent * IndentWidth);
                }
                else
                {
                    _output.Append(Gap(i));
                }
                _output.Append(item.Text);
                if (item.Token == null) continue;
                if (closes)
                {
                    baseIndent = _frames.Pop().Indent;
                    if (item.Kind == TokenKind.RBrace && !_setBraces.Contains(i) && EndsStatementAfterBrace(i)) Current.EndStatement();
                    continue;
                }
                Track(i, baseIndent);
            }
            return _items.Count == 0 ? "" : _output.Append('\n').ToString();
        }

        private bool NeedsBlankLine(int index, bool closes)
            => _items[index].NewLines > 1 && !closes &&
               _items[index - 1].Kind is not (TokenKind.LParen or TokenKind.LBrace or TokenKind.LBracket);

        private int LineIndent(int index, bool closes)
        {
            var frame = Current;
            if (closes) return frame.Indent;
            if (frame.Bracket is TokenKind.LParen or TokenKind.LBracket || frame.IsSet || frame.FirstWord == null) return frame.Inner;
            if (_items[index].Kind == TokenKind.LBrace && !_setBraces.Contains(index)) return frame.Inner; // a body on its own line
            return frame.Inner + 1; // the rest of a statement
        }

        /// <summary>Updates the statement state after a token that is not a closing bracket.</summary>
        private void Track(int index, int baseIndent)
        {
            var item = _items[index];
            var frame = Current;
            var kind = item.Kind;
            if (kind == TokenKind.Semicolon || kind == TokenKind.Comma && frame.CommaEndsStatement)
            {
                frame.EndStatement();
                return;
            }
            var startsStatement = frame.FirstWord == null;
            frame.FirstWord ??= item.Text;
            if (kind == TokenKind.Assign && !IsArrowStart(index)) frame.HasAssignment = true;
            if (kind is not (TokenKind.LParen or TokenKind.LBrace or TokenKind.LBracket)) return;

            var isBody = kind == TokenKind.LBrace && !frame.HasAssignment &&
                (startsStatement || BodyStarters.Contains(frame.FirstWord));
            var word = frame.FirstWord;
            _frames.Push(new Frame
            {
                Bracket = kind,
                Indent = isBody ? Math.Min(baseIndent, frame.Inner) : baseIndent,
                IsSet = _setBraces.Contains(index),
                IsSwitchStage = kind == TokenKind.LParen && At(PreviousToken(index))?.Text == "switch",
                CommaEndsStatement = kind == TokenKind.LBrace && !IsArrowEnd(PreviousToken(index)) &&
                    (!isBody || word is "enum" or "bitfield" || Contains(index, "enum"))
            });
        }

        /// <summary>True when the statement that opens the brace has the word, as in "public enum E {".</summary>
        private bool Contains(int brace, string word)
        {
            for (var i = PreviousToken(brace); i >= 0 && _items[i].Kind is TokenKind.Identifier or TokenKind.Keyword; i = PreviousToken(i))
                if (_items[i].Text == word) return true;
            return false;
        }

        // "}" ends a block, but a struct literal or a lambda body may be followed by the rest of its statement.
        private bool EndsStatementAfterBrace(int index)
            => At(NextToken(index)) is not { Token: not null } next ||
               next.Kind is TokenKind.Identifier or TokenKind.Keyword or TokenKind.Dot or TokenKind.LBrace or TokenKind.RBrace &&
               next.Text is not ("and" or "or" or "as" or "is" or "ifnot");

        private bool IsArrowStart(int index)
            => At(index)?.Kind is TokenKind.Assign or TokenKind.Minus && At(NextToken(index))?.Kind == TokenKind.Greater;

        private bool IsArrowEnd(int index)
            => At(index)?.Kind == TokenKind.Greater && At(PreviousToken(index))?.Kind is TokenKind.Assign or TokenKind.Minus;

        /// <summary>Decides what the tokens that have more than one meaning are, before their spaces are written.</summary>
        private void Classify(int index)
        {
            var previousIndex = PreviousToken(index);
            var previous = At(previousIndex);
            switch (_items[index].Kind)
            {
                case TokenKind.Less when previous?.Text is "map" or "pipe" or "Result":
                    MarkGeneric(index);
                    break;
                case TokenKind.LBrace when IsSetLiteral(previousIndex):
                    _setBraces.Add(index);
                    var depth = 0;
                    for (var i = index; i < _items.Count; i++)
                    {
                        if (_items[i].Kind == TokenKind.LBrace) depth++;
                        else if (_items[i].Kind == TokenKind.RBrace && --depth == 0) { _setBraces.Add(i); break; }
                    }
                    break;
                case TokenKind.Minus when !EndsOperand(previousIndex) && !IsArrowStart(index):
                case TokenKind.Plus when !EndsOperand(previousIndex):
                case TokenKind.Bang or TokenKind.Tilde:
                    _unary.Add(index);
                    break;
                case TokenKind.Question when At(NextToken(index))?.Kind is not (TokenKind.Comma or TokenKind.RParen or TokenKind.Semicolon or
                    TokenKind.Assign or TokenKind.LBrace or TokenKind.Greater):
                    Current.Conditionals++;
                    _spacedColons.Add(index);
                    break;
                case TokenKind.Colon when Current.Conditionals > 0:
                    Current.Conditionals--;
                    _spacedColons.Add(index);
                    break;
                case TokenKind.Colon when previous?.Kind == TokenKind.RParen && IsSwitchHeader(previousIndex):
                    _spacedColons.Add(index);
                    break;
                case TokenKind.LParen when IsWordBeforeParen(previousIndex):
                    _wordsBeforeParen.Add(index);
                    break;
            }
        }

        private bool IsSwitchHeader(int closeIndex)
        {
            var depth = 0;
            for (var i = closeIndex; i >= 0; i--)
            {
                if (_items[i].Kind == TokenKind.RParen) depth++;
                else if (_items[i].Kind == TokenKind.LParen && --depth == 0) return At(PreviousToken(i))?.Text == "switch";
            }
            return false;
        }

        // map<string/int>, pipe<Result<int>>: only these names take type arguments, so x < y is never one of them.
        private void MarkGeneric(int index)
        {
            var depth = 0;
            for (var i = index; i < _items.Count; i++)
            {
                switch (_items[i].Kind)
                {
                    case TokenKind.Less: depth++; break;
                    case TokenKind.Greater when IsArrowEnd(i): continue;
                    case TokenKind.Greater: depth--; break;
                    case TokenKind.ShiftRight: depth -= 2; break;
                    case null or TokenKind.Identifier or TokenKind.Keyword or TokenKind.Dot or TokenKind.Comma or TokenKind.LParen or
                        TokenKind.RParen or TokenKind.LBrace or TokenKind.RBrace or TokenKind.LBracket or TokenKind.RBracket or
                        TokenKind.Minus: continue;
                    case TokenKind.Slash: break;
                    default: return;
                }
                if (depth < 0) return;
                if (depth > 0) continue;
                for (var mark = index; mark <= i; mark++)
                    if (_items[mark].Kind is TokenKind.Less or TokenKind.ShiftRight or TokenKind.Slash ||
                        _items[mark].Kind == TokenKind.Greater && !IsArrowEnd(mark)) _genericBrackets.Add(mark);
                return;
            }
        }

        private bool IsSetLiteral(int previousIndex)
        {
            var previous = At(previousIndex);
            if (previous == null || IsArrowEnd(previousIndex)) return false;
            return previous.Kind is TokenKind.Assign or TokenKind.LParen or TokenKind.Comma or TokenKind.LBracket or
                       TokenKind.EqualEqual or TokenKind.BangEqual || previous.Text == "return" ||
                   previous.Kind == TokenKind.LBrace && _setBraces.Contains(previousIndex);
        }

        private bool EndsOperand(int index)
        {
            var item = At(index);
            return item?.Kind is TokenKind.Identifier or TokenKind.IntegerLiteral or TokenKind.FloatLiteral or TokenKind.DecimalLiteral or
                       TokenKind.StringLiteral or TokenKind.CharLiteral or TokenKind.BoolLiteral or TokenKind.NullLiteral or
                       TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace || item?.Text == "this" || IsValueDot(index) ||
                   _genericBrackets.Contains(index) && item?.Kind is TokenKind.Greater or TokenKind.ShiftRight;
        }

        /// <summary>The "." that stands for the value itself, as in <c>source |: (. > 2)</c>, not a member access.</summary>
        private bool IsValueDot(int index)
        {
            if (At(index)?.Kind != TokenKind.Dot || EndsOperand(PreviousToken(index))) return false;
            var next = At(NextToken(index));
            return next?.Kind != TokenKind.Identifier && (next?.Kind != TokenKind.Keyword || next.Text is "and" or "or" or "is" or "as" or "in");
        }

        private bool IsMember(int index) => At(PreviousToken(index))?.Kind == TokenKind.Dot;

        // Keywords stand apart from "(", except those that name a callable; foreach and ifnot are not lexer keywords.
        private bool IsWordBeforeParen(int index)
        {
            var word = At(index);
            if (word == null || IsMember(index)) return false;
            return word.Kind == TokenKind.Keyword && !IsNameLike(word.Text) || word.Kind == TokenKind.Identifier && word.Text is "foreach" or "ifnot";
        }

        private static bool IsNameLike(string word) => word is "main" or "construct" or "this" or "super" or "swap";

        private string Gap(int index)
        {
            var item = _items[index];
            var before = _items[index - 1];
            if (item.IsLineComment) // an aligned comment keeps its column
                return item.Gap.Length == 0 || item.Gap.Any(c => c != ' ') ? " " : item.Gap;
            if (item.Token == null || before.Token == null) return item.Gap.Length > 0 ? " " : "";
            return NeedsSpace(index) ? " " : "";
        }

        private bool NeedsSpace(int index)
        {
            var item = _items[index];
            var before = _items[index - 1];
            if (IsArrowStart(index - 1)) return false;
            if (_unary.Contains(index - 1)) // "- 5" is two tokens, "-5" is one
                return before.Kind == TokenKind.Minus && item.Kind is TokenKind.IntegerLiteral or TokenKind.FloatLiteral or TokenKind.DecimalLiteral;
            if (_genericBrackets.Contains(index)) return false;
            if (_genericBrackets.Contains(index - 1) && before.Kind is TokenKind.Less or TokenKind.Slash) return false;

            switch (item.Kind)
            {
                case TokenKind.Comma or TokenKind.Semicolon or TokenKind.RParen or TokenKind.RBracket:
                    return false;
                case TokenKind.Question or TokenKind.Colon:
                    return _spacedColons.Contains(index);
                case TokenKind.RBrace:
                    return before.Kind != TokenKind.LBrace && !_setBraces.Contains(index);
            }
            switch (before.Kind)
            {
                case TokenKind.LParen or TokenKind.LBracket:
                case TokenKind.Dot when !IsValueDot(index - 1):
                    return false;
                case TokenKind.Pipe when item.Kind == TokenKind.Colon:
                    return false;
                case TokenKind.LBrace:
                    return !_setBraces.Contains(index - 1);
                case TokenKind.RBrace when item.Kind is TokenKind.Dot or TokenKind.LParen or TokenKind.LBracket:
                    return item.HadSpace; // a type (int{}[]) or the next statement (.x = 1;)
            }
            switch (item.Kind)
            {
                case TokenKind.Dot when before.Text is "unbox" or "ifnot": // not lexer keywords, so they may also be names
                    return item.HadSpace;
                case TokenKind.Dot:
                    return !(EndsOperand(index - 1) || before.Text == "super");
                case TokenKind.Assign when before.Kind is TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or
                    TokenKind.Percent or TokenKind.Ampersand or TokenKind.Pipe or TokenKind.Caret:
                    return item.HadSpace; // "-=" is two tokens
                case TokenKind.LParen:
                    return _wordsBeforeParen.Contains(index) || !IsWord(before) && !IsCloser(index - 1);
                case TokenKind.LBracket:
                    return before.Kind == TokenKind.Keyword && before.Text != "this" || before.Text == "ifnot" ||
                           !IsWord(before) && !IsCloser(index - 1) && before.Kind != TokenKind.StringLiteral;
                case TokenKind.LBrace when At(PreviousToken(index - 1))?.Text is "class" or "struct" or "interface" or "trait" or "task" or
                    "filter" or "extends" or "implements" or "with":
                    return true;
                case TokenKind.LBrace when At(index + 1)?.Kind == TokenKind.RBrace && (before.Kind == TokenKind.Identifier ||
                    IsCloser(index - 1) && (before.Kind != TokenKind.RParen || At(index - 2)?.Kind == TokenKind.LParen)):
                    return item.HadSpace; // int{} and int(){} are types, class C {} has an empty body
            }
            return true;
        }

        private static bool IsWord(Item item) => item.Kind is TokenKind.Identifier or TokenKind.Keyword;

        private bool IsCloser(int index)
            => At(index)?.Kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace ||
               _genericBrackets.Contains(index) && At(index)?.Kind is TokenKind.Greater or TokenKind.ShiftRight;
    }
}
