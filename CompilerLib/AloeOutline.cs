using System.Text;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public enum AloeSymbolKind
{
    Function, Filter, Class, Struct, Enum, Interface, Trait, Task, Exception,
    Constructor, Method, Property, Field, EnumMember, Variable, Constant
}

/// <summary>One declaration of a source file. Lines and columns are 1-based, in UTF-16 units; the end is exclusive.</summary>
/// <param name="Signature">The declaration as written, without its body.</param>
public sealed record AloeSymbol(AloeSymbolKind Kind, string Name, string Signature, int Line, int Column, int EndLine, int EndColumn,
    int NameLine, int NameColumn, IReadOnlyList<AloeSymbol> Children);

/// <summary>
/// Decision 0112: the declarations of one file, read from its tokens alone. A file with errors still has an outline.
/// </summary>
public static class AloeOutline
{
    private static readonly Dictionary<string, AloeSymbolKind> TopLevel = new(StringComparer.Ordinal)
    {
        ["function"] = AloeSymbolKind.Function, ["filter"] = AloeSymbolKind.Filter, ["class"] = AloeSymbolKind.Class,
        ["struct"] = AloeSymbolKind.Struct, ["enum"] = AloeSymbolKind.Enum, ["interface"] = AloeSymbolKind.Interface,
        ["trait"] = AloeSymbolKind.Trait, ["task"] = AloeSymbolKind.Task, ["exception"] = AloeSymbolKind.Exception,
        ["const"] = AloeSymbolKind.Constant
    };

    private static readonly Dictionary<string, AloeSymbolKind> Members = new(StringComparer.Ordinal)
    {
        ["construct"] = AloeSymbolKind.Constructor, ["method"] = AloeSymbolKind.Method,
        ["property"] = AloeSymbolKind.Property, ["field"] = AloeSymbolKind.Field
    };

    private static readonly HashSet<string> Modifiers = new(StringComparer.Ordinal)
    {
        "public", "private", "protected", "static", "readonly", "virtual", "override", "guarded", "extern", "internal",
        "sealed", "abstract", "bitfield", "async", "require"
    };

    /// <summary>The declarations in source order; empty when the text cannot be split into tokens.</summary>
    public static IReadOnlyList<AloeSymbol> Read(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        List<AloeToken> tokens;
        try
        {
            tokens = AloeLexer.Parse(source);
        }
        catch (Exception exception) when (exception is AloeCompileException or FormatException or InvalidOperationException)
        {
            return [];
        }
        return new Reader(tokens).ReadAll(0, tokens.Count - 1, TopLevel);
    }

    private sealed class Reader(List<AloeToken> tokens)
    {
        public List<AloeSymbol> ReadAll(int start, int end, Dictionary<string, AloeSymbolKind> keywords)
        {
            var symbols = new List<AloeSymbol>();
            for (var index = start; index < end;)
            {
                if (ReadDeclaration(index, end, keywords, out var next) is { } symbol) symbols.Add(symbol);
                else next = tokens[index].Kind == TokenKind.LBrace ? GroupEnd(index, end) + 1 : index + 1;
                index = next;
            }
            return symbols;
        }

        private AloeSymbol? ReadDeclaration(int start, int end, Dictionary<string, AloeSymbolKind> keywords, out int next)
        {
            next = start;
            var keyword = start;
            while (keyword < end && Modifiers.Contains(tokens[keyword].Lexeme)) keyword++;
            if (keyword >= end || !keywords.TryGetValue(tokens[keyword].Lexeme, out var kind)) return null;
            var name = kind == AloeSymbolKind.Constructor ? keyword : keyword + 1;
            if (name >= end || kind != AloeSymbolKind.Constructor && tokens[name].Kind != TokenKind.Identifier && tokens[name].Lexeme != "main")
                return null;

            var header = name + 1; // the first token after the signature
            while (header < end && !EndsHeader(header)) header += IsSetSuffix(header) ? 2 : 1;
            var last = header - 1;
            IReadOnlyList<AloeSymbol> children = [];
            var signature = Text(start, header);
            if (header < end && tokens[header].Kind == TokenKind.LBrace)
            {
                last = GroupEnd(header, end);
                if (kind == AloeSymbolKind.Enum) children = ReadEnumMembers(header + 1, last);
                else if (kind == AloeSymbolKind.Filter)
                {
                    var bound = header;
                    while (bound < last && tokens[bound].Lexeme != "bound") bound++;
                    signature = Text(start, bound) + " }"; // its types are inside the braces
                }
                else if (keywords == TopLevel && kind != AloeSymbolKind.Function) children = ReadAll(header + 1, last, Members);
            }
            else if (header < end && tokens[header].Kind is TokenKind.Assign or TokenKind.Semicolon)
            {
                last = header;
                while (last < end - 1 && tokens[last].Kind != TokenKind.Semicolon)
                    last = tokens[last].Kind == TokenKind.LBrace ? GroupEnd(last, end) + 1 : last + 1;
                last = Math.Min(last, end - 1);
            }
            next = last + 1;
            return Symbol(kind, signature, start, last, name, children);
        }

        private List<AloeSymbol> ReadEnumMembers(int start, int end)
        {
            var members = new List<AloeSymbol>();
            for (var index = start; index < end; index++)
            {
                var first = index;
                while (index < end && tokens[index].Kind != TokenKind.Comma) index++;
                if (index > first && tokens[first].Kind == TokenKind.Identifier)
                    members.Add(Symbol(AloeSymbolKind.EnumMember, Text(first, index), first, index - 1, first, []));
            }
            return members;
        }

        private AloeSymbol Symbol(AloeSymbolKind kind, string signature, int start, int last, int name, IReadOnlyList<AloeSymbol> children)
            => new(kind, tokens[name].Lexeme, signature, tokens[start].Line, tokens[start].Column,
                tokens[last].Line, tokens[last].Column + tokens[last].Lexeme.Length, tokens[name].Line, tokens[name].Column, children);

        // A declaration that is still being typed ends where the next one starts.
        private bool EndsHeader(int index)
            => tokens[index].Kind is TokenKind.Semicolon or TokenKind.Assign or TokenKind.RBrace ||
               tokens[index].Kind == TokenKind.LBrace && !IsSetSuffix(index) ||
               tokens[index].Kind == TokenKind.Keyword &&
               (TopLevel.ContainsKey(tokens[index].Lexeme) || Members.ContainsKey(tokens[index].Lexeme) || Modifiers.Contains(tokens[index].Lexeme) && tokens[index].Lexeme != "guarded");

        // T{} is a set type, as in the parser.
        private bool IsSetSuffix(int index)
            => index + 2 < tokens.Count && tokens[index].Kind == TokenKind.LBrace && tokens[index + 1].Kind == TokenKind.RBrace &&
               tokens[index + 2].Kind is TokenKind.Assign or TokenKind.Semicolon or TokenKind.Comma or TokenKind.RParen or TokenKind.LBrace;

        /// <summary>The index of the matching '}', or the last token before <paramref name="end"/> when it is missing.</summary>
        private int GroupEnd(int open, int end)
        {
            var depth = 0;
            for (var index = open; index < end; index++)
            {
                if (tokens[index].Kind == TokenKind.LBrace) depth++;
                else if (tokens[index].Kind == TokenKind.RBrace && --depth == 0) return index;
            }
            return end - 1;
        }

        /// <summary>The tokens as written, with one space for each gap; comments are left out.</summary>
        private string Text(int start, int end)
        {
            var text = new StringBuilder();
            for (var index = start; index < end; index++)
            {
                if (index > start && tokens[index].Position > tokens[index - 1].Position + tokens[index - 1].Lexeme.Length) text.Append(' ');
                text.Append(tokens[index].Lexeme);
            }
            return text.ToString();
        }
    }
}
