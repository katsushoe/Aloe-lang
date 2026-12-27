using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

/// <summary>The groups of completions, in the order in which an editor should show them.</summary>
public enum AloeCompletionGroup
{
    Local, Member, Declaration, BuiltIn, Keyword
}

/// <summary>One name that fits at a position of a source file (decision 0113).</summary>
/// <param name="Kind">What the name is; null for a keyword or a built-in type.</param>
/// <param name="Signature">The declaration, or a short description of a built-in name; null when nothing is known.</param>
/// <param name="Container">The type that declares a member, or the namespace of an imported name.</param>
public sealed record AloeCompletion(AloeCompletionGroup Group, AloeSymbolKind? Kind, string Name, string? Signature = null, string? Container = null);

public sealed partial class AloeCompiler
{
    // Stands in the source for the word at the cursor, so that the text is checked as if a name had been typed there.
    private const string CompletionMark = "aloe_completion_mark__";

    private static readonly string[] FileKeywords =
        ["bitfield", "class", "const", "enum", "exception", "filter", "function", "import", "interface", "internal", "namespace", "sealed", "struct", "task", "trait"];

    private static readonly string[] TypeBodyKeywords =
        ["construct", "extern", "field", "guarded", "method", "override", "private", "property", "protected", "public", "readonly", "require", "static", "virtual"];

    private static readonly string[] FilterKeywords = ["bound", "error", "in", "on", "out"];

    private static readonly string[] CodeKeywords =
        ["and", "as", "break", "catch", "const", "continue", "delete", "else", "false", "finally", "foreach", "guarded", "if", "ifnot", "in", "invalid", "is", "let", "lock",
         "new", "not", "or", "own", "return", "super", "swap", "this", "throw", "true", "try", "unbox", "var", "while", "with"];

    private static readonly string[] ScalarTypes = ["bool", "boolean", "byte", "char", "decimal", "float", "int", "string"];
    private static readonly string[] OtherTypes = ["map", "object", "pipe", "Result", "Error", "ExceptionInfo"];
    private static readonly string[] BoxTypes = ["Boolean", "Byte", "Char", "Decimal", "Float", "Integer", "String"];

    private static readonly string[] SourceConstants = ["__CLASS__", "__DIR__", "__FILE__", "__FUNCTION__", "__LINE__", "__METHOD__", "__TRAIT__"];

    /// <summary>What stands before the dot at the cursor.</summary>
    /// <param name="IsStatic">The type itself, not a value of it.</param>
    /// <param name="IsThis">this.</param>
    /// <param name="IsOwned">A variable inside own or lock, whose fields can be used.</param>
    /// <param name="CurrentClass">The class of the code at the cursor.</param>
    private sealed record CompletionReceiver(string TypeName, bool IsStatic, bool IsThis, bool IsOwned, string? CurrentClass);

    /// <summary>The question of a check that looks for completions. Positions are indexes of tokens.</summary>
    private sealed class CompletionRequest
    {
        public required int Mark { get; init; }
        public int? Dot { get; init; }       // the dot before the mark
        public int Start { get; init; } = -1; // where the expression before the dot starts; the dot itself inside with
        public bool IsAnswered { get; set; }
        public List<CompletionReceiver> Receivers { get; } = new();
    }

    private sealed class CompletionAnsweredException : Exception;

    /// <summary>
    /// Decision 0113: the names that fit at a 1-based position of a file. The word at the position is not a filter: all names
    /// that could stand in its place are returned. Empty in comments and strings, and where a new name is declared.
    /// </summary>
    public IReadOnlyList<AloeCompletion> Complete(string entryPath, int line, int column, AloeSourceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entryPath);
        var entry = Path.GetFullPath(entryPath);
        var text = options?.SourceTexts?.GetValueOrDefault(entry) ?? File.ReadAllText(entry);
        if (MarkText(text, line, column) is not { } marked) return [];
        List<AloeToken> source;
        try
        {
            source = AloeLexer.Parse(marked);
        }
        catch (Exception exception) when (exception is AloeCompileException or FormatException or InvalidOperationException)
        {
            return [];
        }
        var position = source.FindIndex(IsMark);
        if (position < 0) return []; // in a comment or a string
        var place = new CompletionPlace(source, position, AloeOutline.Read(marked));
        if (place.Kind == CompletionPlaceKind.None) return [];
        // Blocks that are not closed yet would hide all declarations of the file.
        var open = source.Count(token => token.Kind == TokenKind.LBrace) - source.Count(token => token.Kind == TokenKind.RBrace);
        if (open > 0) marked += "\n" + new string('}', open);

        var texts = new Dictionary<string, string>(options?.SourceTexts ?? new Dictionary<string, string>(), SymbolPathComparer) { [entry] = marked };
        var checkOptions = new AloeSourceOptions { SourceRoot = options?.SourceRoot, PackageRoots = options?.PackageRoots ?? [], SourceTexts = texts };
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        var symbols = new SymbolRecorder();
        List<AloeToken> tokens = [];
        Parser? parser = null;
        CompletionRequest? request = null;
        try
        {
            tokens = ResolveFiles(entry, checkOptions, out var standardNames, out var packages, paths, checkOnly: true, symbols.Names);
            request = FindRequest(tokens);
            parser = new Parser(tokens)
            {
                SourcePathValue = SourcePath, DebugBuildValue = DebugBuild, StandardNamesValue = standardNames, PackagesValue = packages,
                WarningSink = [], CheckOnlyValue = true, SymbolsValue = symbols, CompletionValue = request,
                EndAtSemicolon = request.Dot is { } dot
                    ? () => tokens[dot] = new AloeToken(TokenKind.Semicolon, ";", tokens[dot].Position, tokens[dot].Line, tokens[dot].Column, tokens[dot].SourcePath)
                    : null
            };
            parser.CompileProgram();
        }
        catch (Exception)
        {
            // The mark is an unknown name, so an error is the normal end. What was learned before it is the answer.
            parser?.CloseSymbolScopes();
        }

        var index = new SymbolIndex(tokens, symbols, parser, paths, texts);
        var items = place.Kind == CompletionPlaceKind.Member
            ? MemberCompletions(place, source, position, request, tokens, symbols, index, parser)
            : NameCompletions(place, entry, request?.Mark ?? -1, tokens, symbols, index, parser);
        // The first of several names wins: a local variable hides a function.
        return items.Where(item => item.Name != CompletionMark).DistinctBy(item => item.Name, StringComparer.Ordinal).ToList();
    }

    private static bool IsMark(AloeToken token) => token.Kind == TokenKind.Identifier && token.Lexeme == CompletionMark;

    /// <summary>The text with the word at a position replaced by the mark; null when the position is not in the text.</summary>
    private static string? MarkText(string text, int line, int column)
    {
        var start = text.StartsWith('\uFEFF') ? 1 : 0;
        for (var number = 1; number < line; number++)
        {
            start = text.IndexOf('\n', start) + 1;
            if (start == 0) return null;
        }
        var end = text.IndexOf('\n', start);
        if (end < 0) end = text.Length;
        var from = start + column - 1;
        if (line < 1 || column < 1 || from > end) return null;
        var to = from;
        bool IsWord(int at) => at >= start && at < end && (char.IsAsciiLetterOrDigit(text[at]) || text[at] == '_');
        while (IsWord(from - 1)) from--;
        while (IsWord(to)) to++;
        if (from < to && char.IsAsciiDigit(text[from])) return null; // a number
        return text[..from] + CompletionMark + text[to..];
    }

    private static CompletionRequest FindRequest(List<AloeToken> tokens)
    {
        var mark = tokens.FindIndex(IsMark);
        return mark > 0 && tokens[mark - 1].Kind == TokenKind.Dot
            ? new CompletionRequest { Mark = mark, Dot = mark - 1, Start = ReceiverStart(tokens, mark - 1) }
            : new CompletionRequest { Mark = mark };
    }

    /// <summary>Where the expression before a dot starts: a.b(c)[d] or (a as T) or new T(). The dot itself when there is none.</summary>
    private static int ReceiverStart(List<AloeToken> tokens, int dot)
    {
        var start = dot;
        while (true)
        {
            var end = start - 1; // the last token of the part before
            if (end < 0 || tokens[end].Lexeme is "delete" or "unbox" or "ifnot") return start; // words that the lexer reads as names
            if (tokens[end].Kind is TokenKind.RParen or TokenKind.RBracket)
            {
                var isCall = tokens[end].Kind == TokenKind.RParen;
                var open = OpeningBracket(tokens, end);
                if (open < 0) return start;
                start = open;
                if (open > 0 && (tokens[open - 1].Kind == TokenKind.Identifier || !isCall && EndsOperand(tokens[open - 1])))
                {
                    if (tokens[open - 1].Kind != TokenKind.Identifier) continue; // a[0][1] or f()[0]
                    start = open - 1;
                }
                else return start;
            }
            else if (tokens[end].Kind == TokenKind.Identifier || tokens[end].Lexeme == "this") start = end;
            else return start;
            if (start > 0 && tokens[start - 1].Lexeme == "new") return start - 1;
            if (start == 0 || tokens[start - 1].Kind != TokenKind.Dot) return start;
            start--; // a dot: with no operand before it, it reads a member of the with target
        }
    }

    private static bool EndsOperand(AloeToken token)
        => token.Kind is TokenKind.Identifier or TokenKind.RParen or TokenKind.RBracket || token.Lexeme == "this";

    private static int OpeningBracket(List<AloeToken> tokens, int close)
    {
        var depth = 0;
        for (var index = close; index >= 0; index--)
        {
            if (tokens[index].Kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace) depth++;
            else if (tokens[index].Kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace && --depth == 0) return index;
        }
        return -1;
    }

    // ---- where the cursor is ----

    private enum CompletionPlaceKind { None, File, TypeBody, Type, EnumValue, Member, Code }

    private sealed class CompletionPlace
    {
        public CompletionPlaceKind Kind { get; }
        public IReadOnlyList<AloeSymbol> Outline { get; }

        /// <summary>After | or |:, or inside filter(...): the name of a filter fits.</summary>
        public bool IsStage { get; }

        /// <summary>The declaration of the file around the position, and the one of its members.</summary>
        public AloeSymbol? Outer { get; }
        public AloeSymbol? Inner { get; }

        public CompletionPlace(List<AloeToken> tokens, int position, IReadOnlyList<AloeSymbol> outline)
        {
            Outline = outline;
            var mark = tokens[position];
            bool Contains(AloeSymbol symbol)
                => (symbol.Line, symbol.Column).CompareTo((mark.Line, mark.Column)) <= 0 && (mark.Line, mark.Column).CompareTo((symbol.EndLine, symbol.EndColumn)) < 0;
            Outer = outline.FirstOrDefault(Contains);
            Inner = Outer?.Children.FirstOrDefault(Contains);
            Kind = FindKind(tokens, position);
            bool Is(int back, params string[] words) => position >= back && words.Contains(tokens[position - back].Lexeme);
            IsStage = Is(1, "|", "|:") || Is(1, ":") && Is(2, "|") || Is(1, "(") && Is(2, "filter");
        }

        private CompletionPlaceKind FindKind(List<AloeToken> tokens, int position)
        {
            if (position == 0) return CompletionPlaceKind.File;
            var previous = tokens[position - 1];
            var statement = position - 1; // the start of the line of an import
            while (statement > 0 && (tokens[statement].Kind is TokenKind.Identifier or TokenKind.Dot || tokens[statement].Lexeme == "as")) statement--;
            if (tokens[statement].Lexeme is "import" or "namespace") return CompletionPlaceKind.None;
            if (previous.Kind == TokenKind.Dot) return CompletionPlaceKind.Member;
            if (previous.Lexeme is "function" or "filter" or "class" or "struct" or "enum" or "interface" or "trait" or "task" or "exception" or
                    "let" or "var" or "const" or "field" or "method" or "property" ||
                previous.Kind is TokenKind.IntegerLiteral or TokenKind.FloatLiteral or TokenKind.DecimalLiteral or TokenKind.StringLiteral or TokenKind.CharLiteral)
                return CompletionPlaceKind.None;
            if (previous.Lexeme is "new" or "is" or "extends" or "implements" || previous.Kind == TokenKind.Colon && IsTypeColon(tokens, position - 1))
                return CompletionPlaceKind.Type;
            if (IsNewVariable(tokens, position)) return CompletionPlaceKind.None;
            if (Outer == null) return CompletionPlaceKind.File;
            if (Outer.Kind == AloeSymbolKind.Enum) // a new member, or the value of one
                return previous.Kind is TokenKind.LBrace or TokenKind.Comma ? CompletionPlaceKind.None : CompletionPlaceKind.EnumValue;
            if (Outer.Kind is AloeSymbolKind.Function or AloeSymbolKind.Filter or AloeSymbolKind.Constant || Inner != null) return CompletionPlaceKind.Code;
            return previous.Lexeme == "with" || previous.Kind == TokenKind.Comma ? CompletionPlaceKind.Type : CompletionPlaceKind.TypeBody;
        }

        // name: Type and ): Type, but not { field: value } or [key: value].
        private static bool IsTypeColon(List<AloeToken> tokens, int colon)
        {
            if (colon < 2) return false;
            if (tokens[colon - 1].Kind == TokenKind.RParen)
                return Enclosing(tokens, colon) is var outer && (outer < 0 || tokens[outer].Kind != TokenKind.LBracket); // not a key of a map
            if (tokens[colon - 1].Kind != TokenKind.Identifier) return false;
            if (tokens[colon - 2].Lexeme is "let" or "var" or "const" or "field" or "property" or "exception" or "class" or "interface") return true;
            return tokens[colon - 2].Kind is TokenKind.LParen or TokenKind.Comma && Enclosing(tokens, colon) is var open and >= 0 && tokens[open].Kind == TokenKind.LParen;
        }

        // A parameter, or the variable of foreach, catch, bound or on error.
        private static bool IsNewVariable(List<AloeToken> tokens, int position)
            => tokens[position - 1].Kind is TokenKind.LParen or TokenKind.Comma && Enclosing(tokens, position) is var open and >= 1 &&
               tokens[open].Kind == TokenKind.LParen &&
               (tokens[open - 1].Lexeme is "construct" or "foreach" or "catch" or "bound" || open >= 2 && tokens[open - 2].Lexeme == "on" || open >= 2 && tokens[open - 2].Lexeme is "function" or "method");

        /// <summary>The bracket that is open at a position; -1 at the level of the file.</summary>
        private static int Enclosing(List<AloeToken> tokens, int position)
        {
            var depth = 0;
            for (var index = position - 1; index >= 0; index--)
            {
                if (tokens[index].Kind is TokenKind.RParen or TokenKind.RBracket or TokenKind.RBrace) depth++;
                else if (tokens[index].Kind is TokenKind.LParen or TokenKind.LBracket or TokenKind.LBrace && depth-- == 0) return index;
            }
            return -1;
        }
    }

    // ---- members ----

    private static IEnumerable<AloeCompletion> MemberCompletions(CompletionPlace place, List<AloeToken> source, int position,
        CompletionRequest? request, List<AloeToken> tokens, SymbolRecorder symbols, SymbolIndex index, Parser? parser)
    {
        // Names that the parser reads itself, not as types.
        var before = position >= 2 ? source[position - 2] : null;
        if (before is { Kind: TokenKind.Greater } or { Kind: TokenKind.ShiftRight })
            return [BuiltInMember(AloeSymbolKind.Method, "create", "create(capacity: int)", "pipe<T>")];
        if (before?.Lexeme == "GC" && (position < 3 || source[position - 3].Kind != TokenKind.Dot))
            return
            [
                BuiltInMember(AloeSymbolKind.Property, "debug", "debug: bool", "GC"), BuiltInMember(AloeSymbolKind.Method, "finish", "finish()", "GC"),
                BuiltInMember(AloeSymbolKind.Method, "require", "require()", "GC")
            ];
        if (before?.Lexeme == "Array" && request?.Receivers.Count is null or 0 && source[position - 3].Kind != TokenKind.Dot) // decision 0123
            return [BuiltInMember(AloeSymbolKind.Method, "fill", "fill(array: T[], value: T)", "Array")];
        if (before?.Lexeme == "Result" && request?.Receivers.Count is null or 0 && source[position - 3].Kind != TokenKind.Dot)
            return [BuiltInMember(AloeSymbolKind.Method, "Err", "Err(error: Error)", "Result"), BuiltInMember(AloeSymbolKind.Method, "Ok", "Ok(value: T)", "Result")];
        if (request != null && parser != null)
        {
            if (request.Receivers.Count > 0) return request.Receivers.SelectMany(receiver => MembersOf(receiver, index, parser));
            // In a stage of a pipeline the parser looks the mark up as a field of the element or as a member of an enum.
            if (request.Mark >= 0 && symbols.Owners.TryGetValue(tokens[request.Mark], out var owner))
                return MembersOf(new CompletionReceiver(owner, before?.Kind == TokenKind.Identifier, false, IsOwned: true, null), index, parser);
        }
        // The values of enum members, and files with an error in a declaration.
        return place.Outline.Where(symbol => symbol.Kind == AloeSymbolKind.Enum && symbol.Name == before?.Lexeme).SelectMany(EnumMembers);
    }

    private static IEnumerable<AloeCompletion> EnumMembers(AloeSymbol symbol)
        => symbol.Children.Select(member => new AloeCompletion(AloeCompletionGroup.Member, member.Kind, member.Name, member.Signature, symbol.Name));

    private static AloeCompletion BuiltInMember(AloeSymbolKind kind, string name, string signature, string container)
        => new(AloeCompletionGroup.Member, kind, name, signature, container);

    private static IEnumerable<AloeCompletion> MembersOf(CompletionReceiver receiver, SymbolIndex index, Parser parser)
    {
        var declared = receiver.IsStatic
            ? index.MembersOf(receiver.TypeName).Select(member => (Owner: receiver.TypeName, Member: member))
            : WithInherited(receiver.TypeName, index, parser);
        return declared.Where(item => IsVisible(receiver, item.Owner, item.Member) && !(item.Member.Name == "run" && parser.IsTask(item.Owner)))
            .OrderBy(item => HasModifier(item.Member, "require")) // the declaration of another type of the object is better
            .Select(item => new AloeCompletion(AloeCompletionGroup.Member, item.Member.Kind, item.Member.Name, item.Member.Signature, item.Member.Container))
            .Concat(parser.BuiltInMembers(receiver.TypeName, receiver.IsStatic));
    }

    /// <summary>The members of a type and of the types it extends, applies or implements, nearest first.</summary>
    private static IEnumerable<(string Owner, AloeSymbolInfo Member)> WithInherited(string typeName, SymbolIndex index, Parser? parser)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>([typeName]);
        while (queue.TryDequeue(out var owner))
        {
            if (!visited.Add(owner)) continue;
            foreach (var member in index.MembersOf(owner)) yield return (owner, member);
            foreach (var parent in parser?.ParentTypes(owner) ?? []) queue.Enqueue(parent);
        }
    }

    private static bool HasModifier(AloeSymbolInfo member, string modifier)
        => member.Signature.Split(' ').TakeWhile(word => word is not ("method" or "field" or "property" or "construct")).Contains(modifier);

    /// <summary>The rules of the compiler for the use of a member; what it rejects is not offered.</summary>
    private static bool IsVisible(CompletionReceiver receiver, string owner, AloeSymbolInfo member)
    {
        if (member.Kind == AloeSymbolKind.EnumMember) return receiver.IsStatic;
        if (HasModifier(member, "static") != receiver.IsStatic) return false;
        var isPrivate = HasModifier(member, "private");
        if (receiver.IsThis) return !isPrivate || owner == receiver.TypeName;
        if (receiver.IsStatic) return member.Kind != AloeSymbolKind.Field && (HasModifier(member, "public") || HasModifier(member, "extern"));
        if (isPrivate || HasModifier(member, "protected"))
            return member.Kind == AloeSymbolKind.Field && receiver.IsOwned && owner == receiver.CurrentClass;
        return member.Kind != AloeSymbolKind.Field || receiver.IsOwned;
    }

    // ---- names ----

    private static IEnumerable<AloeCompletion> NameCompletions(CompletionPlace place, string entry, int mark, List<AloeToken> tokens, SymbolRecorder symbols,
        SymbolIndex index, Parser? parser)
    {
        static IEnumerable<AloeCompletion> Words(AloeCompletionGroup group, IEnumerable<string> names, string? signature = null)
            => names.Select(name => new AloeCompletion(group, null, name, signature));

        if (place.Kind == CompletionPlaceKind.File) return Words(AloeCompletionGroup.Keyword, FileKeywords);
        if (place.Kind == CompletionPlaceKind.TypeBody) return Words(AloeCompletionGroup.Keyword, TypeBodyKeywords);
        if (place.Kind == CompletionPlaceKind.EnumValue) return EnumMembers(place.Outer!).Concat(place.Outline
            .Where(symbol => symbol.Kind == AloeSymbolKind.Enum).Select(symbol => new AloeCompletion(AloeCompletionGroup.Declaration, symbol.Kind, symbol.Name, symbol.Signature)));

        // Name { field: value }: the parser has looked the mark up as a field of the struct.
        if (mark >= 0 && symbols.Owners.TryGetValue(tokens[mark], out var literal) && parser != null && tokens[mark - 1].Kind is TokenKind.LBrace or TokenKind.Comma)
            return MembersOf(new CompletionReceiver(literal, false, false, IsOwned: true, null), index, parser).Where(item => item.Kind == AloeSymbolKind.Field);

        var result = new List<AloeCompletion>();
        var onlyTypes = place.Kind == CompletionPlaceKind.Type;
        if (!onlyTypes)
        {
            result.AddRange(symbols.Locals.Where(local => mark >= 0 && local.Start <= mark && mark < local.End && !local.Name.Lexeme.StartsWith('$'))
                .OrderByDescending(local => local.Start)
                .Select(local => new AloeCompletion(AloeCompletionGroup.Local, AloeSymbolKind.Variable, local.Name.Lexeme, $"{local.Name.Lexeme}: {local.Type}")));
            result.AddRange(OwnMembers(place, entry, index, parser));
            if (parser != null) result.AddRange(parser.WithEnums(mark).SelectMany(name => MembersOf(new CompletionReceiver(name, true, false, false, null), index, parser)));
        }

        // Without the result of the resolver (an error in a declaration or an import), the names of the file itself remain.
        foreach (var (name, (internalName, ns)) in symbols.Names.Visible)
        {
            var found = index.Global(internalName);
            var isStandard = ns == "aloe" || ns.StartsWith("aloe.", StringComparison.Ordinal);
            var kind = found?.Kind ?? (!isStandard ? null : char.IsUpper(name[0])
                ? internalName.EndsWith("LogLevel", StringComparison.Ordinal) ? AloeSymbolKind.Enum : AloeSymbolKind.Variable
                : AloeSymbolKind.Function);
            result.Add(new AloeCompletion(isStandard ? AloeCompletionGroup.BuiltIn : AloeCompletionGroup.Declaration, kind, name, found?.Signature, ns.Length > 0 ? ns : null));
        }
        result.AddRange(place.Outline.Select(symbol => new AloeCompletion(AloeCompletionGroup.Declaration, symbol.Kind, symbol.Name, symbol.Signature)));
        if (onlyTypes) result.RemoveAll(item => item.Kind is not (AloeSymbolKind.Class or AloeSymbolKind.Struct or AloeSymbolKind.Enum or
            AloeSymbolKind.Interface or AloeSymbolKind.Trait or AloeSymbolKind.Task or AloeSymbolKind.Exception));
        result.RemoveAll(item => item.Name == "main");

        result.AddRange(Words(AloeCompletionGroup.BuiltIn, ScalarTypes.Concat(OtherTypes).Concat(BoxTypes).Concat(AloeExceptionTypes.Names), "built-in type"));
        if (onlyTypes) return result;
        result.AddRange(HostIntrinsicCatalog.All.Select(item => new AloeCompletion(AloeCompletionGroup.BuiltIn, AloeSymbolKind.Function, item.Name,
            $"{item.Name}({string.Join(", ", item.ParameterTypes.Select(type => type.ToString().ToLowerInvariant()))}): {item.ReturnType.ToString().ToLowerInvariant()}")));
        result.AddRange(Words(AloeCompletionGroup.BuiltIn, SourceConstants.Append("GC").Append("Array")));
        result.AddRange(Words(AloeCompletionGroup.Keyword, CodeKeywords));
        if (place.Outer?.Kind == AloeSymbolKind.Filter) result.AddRange(Words(AloeCompletionGroup.Keyword, FilterKeywords));
        if (place.IsStage && parser != null) // source | stage and source |: stage
            result.AddRange(parser.FilterNames.Concat(["filter", "map", "switch"]).Select(name => new AloeCompletion(AloeCompletionGroup.BuiltIn, AloeSymbolKind.Filter, name)));
        if (place.Inner?.Kind == AloeSymbolKind.Property) result.AddRange(Words(AloeCompletionGroup.Keyword, ["get", "set"]));
        return result;
    }

    /// <summary>What the code of a type can use by a simple name: methods of the object and the static fields of the type.</summary>
    private static IEnumerable<AloeCompletion> OwnMembers(CompletionPlace place, string entry, SymbolIndex index, Parser? parser)
    {
        if (place.Outer is not { Kind: AloeSymbolKind.Class or AloeSymbolKind.Struct } type || place.Inner is not { } code ||
            index.InternalName(entry, type) is not { } typeName)
            return [];
        // The initializer of a field is static code.
        var isStatic = code.Kind == AloeSymbolKind.Field ||
            code.Signature.Split(' ').TakeWhile(word => word is not ("method" or "property")).Contains("static");
        return WithInherited(typeName, index, parser)
            .Where(item => item.Member.Kind == AloeSymbolKind.Method && !isStatic && !HasModifier(item.Member, "static") &&
                    (item.Owner == typeName || !HasModifier(item.Member, "private")) ||
                item.Member.Kind == AloeSymbolKind.Field && isStatic && HasModifier(item.Member, "static") && item.Owner == typeName)
            .Select(item => new AloeCompletion(AloeCompletionGroup.Member, item.Member.Kind, item.Member.Name, item.Member.Signature, item.Member.Container));
    }

    private sealed partial class Parser
    {
        /// <summary>Decision 0113: set by a check that looks for completions; only the function at the mark is compiled.</summary>
        public CompletionRequest? CompletionValue { get; init; }

        /// <summary>Turns the dot before the mark into the end of an expression.</summary>
        public Action? EndAtSemicolon { get; init; }

        private bool? _completionIsInFunction;

        /// <summary>The filters of the language and of the program.</summary>
        public IEnumerable<string> FilterNames => _filterByName.Keys;

        /// <summary>The enums whose members can be written without the type, from with (Type).</summary>
        public IEnumerable<string> WithEnums(int mark)
            => CompletionValue?.Mark == mark ? _typeWithScopes.SelectMany(contexts => contexts).Where(context => _enumMembers.ContainsKey(context.TypeName))
                .Select(context => context.TypeName) : [];

        public bool IsTask(string typeName) => _classes.TryGetValue(typeName, out var classInfo) && classInfo.IsTask;

        private bool IsOutsideCompletion(FunctionSignature function)
        {
            if (CompletionValue is not { } request) return false;
            bool Contains(FunctionSignature item) => item.BodyStart <= request.Mark && request.Mark < item.BodyEnd;
            // The initializer of a static field is compiled with main.
            return (_completionIsInFunction ??= _functions.Any(Contains)) && !Contains(function);
        }

        /// <summary>At the start of the expression before the mark: finds its type, and ends the check.</summary>
        private void AnswerCompletion()
        {
            if (CompletionValue is not { IsAnswered: false, Dot: { } dot } request || _position != request.Start) return;
            request.IsAnswered = true;
            var currentClass = _currentFunction?.DeclaringClass;
            void Add(string? typeName, bool isStatic = false, bool isThis = false, bool isOwned = false)
            {
                if (typeName != null) request.Receivers.Add(new CompletionReceiver(typeName, isStatic, isThis, isOwned, currentClass));
            }

            if (request.Start == dot)
            {
                foreach (var context in _typeWithScopes.SelectMany(contexts => contexts))
                    Add(context.TypeName, isStatic: context.InstanceSlot == null,
                        isOwned: context.InstanceSlot is { } slot && (_structs.ContainsKey(context.TypeName) || IsOwnedSlot(slot) || context.TypeName == currentClass));
            }
            else if (Current.Lexeme == "this" && dot == _position + 1)
                Add(_constructingStruct?.Name ?? _currentFunction?.DeclaringStruct ?? _currentFunction?.DeclaringTrait ?? currentClass, isThis: true);
            else
            {
                var name = Current.Lexeme;
                var isName = dot == _position + 1;
                var local = isName && TryResolveLocal(name, out var found) ? found : null;
                if (isName && local == null && (_classes.ContainsKey(name) || _enumMembers.ContainsKey(name) || TryGetNamedBoxType(name, out _))) Add(name, isStatic: true);
                else
                {
                    EndAtSemicolon!();
                    var type = ParseExpression();
                    if (type is ExprType.Object or ExprType.Struct or ExprType.Task)
                        Add(_lastExpressionClassName ?? local?.ClassName, isOwned: type == ExprType.Struct || local != null && IsOwnedSlot(local.Slot));
                }
            }
            throw new CompletionAnsweredException();
        }

        /// <summary>The members that no source file declares.</summary>
        public IEnumerable<AloeCompletion> BuiltInMembers(string typeName, bool isStatic)
        {
            AloeCompletion Method(string name, string signature) => BuiltInMember(AloeSymbolKind.Method, name, signature, DisplayName(typeName));
            AloeCompletion Property(string name, string type) => BuiltInMember(AloeSymbolKind.Property, name, $"{name}: {type}", DisplayName(typeName));

            if (isStatic && TryGetNamedBoxType(typeName, out var parsed)) // decision 0120
                return NumericParse(parsed) == null ? [] : [Method("Parse", $"Parse(value: string): {FormatType(parsed)}")];
            if (isStatic)
                return _enumMembers.TryGetValue(typeName, out var members)
                    ? members.Select(member => BuiltInMember(AloeSymbolKind.EnumMember, member.Key, $"{member.Key} = {member.Value}", DisplayName(typeName))) : [];
            if (_structs.TryGetValue(typeName, out var structInfo)) // the fields of Error, Result<T> and exceptions
                return structInfo.Fields.Where(field => !field.IsPrivate && !field.Name.StartsWith('$'))
                    .Select(field => BuiltInMember(AloeSymbolKind.Field, field.Name, $"{field.Name}: {DisplayType(field.Type, field.ClassName)}", DisplayName(typeName)));
            if (TryGetNamedBoxType(typeName, out var primitive))
            {
                var target = FormatType(primitive);
                return [Method($"To{char.ToUpperInvariant(target[0])}{target[1..]}", $"To{char.ToUpperInvariant(target[0])}{target[1..]}(): {target}")];
            }
            if (IsPipeTypeName(typeName)) return [Method("close", "close()"), Method("write", $"write(value: {typeName[5..^1]})")];
            if (IsMapType(typeName))
                return
                [
                    Property("Count", "int"), Method("ContainsKey", "ContainsKey(key): bool"), Method("Remove", "Remove(key)"), Method("Set", "Set(key, value)")
                ];
            if (TryGetArrayElementType(typeName, out _))
            {
                var element = DisplayName(typeName[..^2]);
                if (typeName.EndsWith("[]", StringComparison.Ordinal)) return [Property("Length", "int")];
                if (typeName.EndsWith("()", StringComparison.Ordinal))
                    return [Property("Length", "int"), Method("Add", $"Add(value: {element})"), Method("RemoveAt", "RemoveAt(index: int)")];
                return
                [
                    Property("Count", "int"), Method("Add", $"Add(value: {element})"), Method("Clear", "Clear()"), Method("Contains", $"Contains(value: {element}): bool"),
                    Method("ExceptWith", $"ExceptWith(other: {element}{{}})"), Method("IntersectWith", $"IntersectWith(other: {element}{{}})"),
                    Method("Remove", $"Remove(value: {element})"), Method("UnionWith", $"UnionWith(other: {element}{{}})")
                ];
            }
            return IsTask(typeName) ? [Method("start", "start()"), Method("stop", "stop()")] : [];
        }
    }
}
