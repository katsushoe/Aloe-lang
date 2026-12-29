using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        // Decision 0129: a class, interface, trait or exception may be used before its declaration and from any file.
        // The names are known before any member is read, and a type is collected after the types in its header
        // (extends, implements, with). A program whose types are already in that order compiles to the same code as before.
        private readonly Dictionary<string, int> _typeDeclarations = new(StringComparer.Ordinal);
        private readonly HashSet<int> _collectingTypes = new();
        private readonly Dictionary<int, int> _collectedTypeEnds = new();
        private readonly Dictionary<string, int> _exceptionDeclarations = new(StringComparer.Ordinal);

        private void FindTypeDeclarations()
        {
            _typeDeclarations.Clear();
            _collectingTypes.Clear();
            _collectedTypeEnds.Clear();
            _exceptionDeclarations.Clear();
            var depth = 0;
            for (var position = 0; TokenAt(position).Kind != TokenKind.EndOfFile; position++)
            {
                var token = TokenAt(position);
                if (token.Kind == TokenKind.LBrace) depth++;
                else if (token.Kind == TokenKind.RBrace) depth--;
                if (depth != 0) continue;
                var start = position;
                if (token.Lexeme == "sealed" && TokenAt(position + 1).Lexeme == "class") position++;
                if (TokenAt(position + 1).Kind != TokenKind.Identifier) continue;
                // A second declaration of a name is reported when it is collected.
                if (TokenAt(position).Lexeme is "class" or "interface" or "trait")
                    _typeDeclarations.TryAdd(TokenAt(position + 1).Lexeme, start);
                else if (TokenAt(position).Lexeme == "exception")
                    _exceptionDeclarations.TryAdd(TokenAt(position + 1).Lexeme, start);
            }
        }

        /// <summary>Collects the class, interface or trait at a top-level position, or skips it if a derived type needed it earlier.</summary>
        private bool CollectTypeDeclaration(ref int position)
        {
            if (_collectedTypeEnds.TryGetValue(position, out var end))
            {
                position = end;
                return true;
            }
            var start = position;
            var isSealed = TokenAt(position).Lexeme == "sealed" && TokenAt(position + 1).Lexeme == "class";
            if (!isSealed && TokenAt(position).Lexeme is not ("class" or "interface" or "trait"))
                return false;
            _collectingTypes.Add(start);
            if (isSealed) position++;
            if (TokenAt(position).Lexeme == "interface") CollectInterfaceSignature(ref position);
            else if (TokenAt(position).Lexeme == "trait") CollectTraitSignature(ref position);
            else CollectClassSignature(ref position, isSealed);
            _collectingTypes.Remove(start);
            _collectedTypeEnds.Add(start, position);
            return true;
        }

        /// <summary>Collects the type that a header names, so that its members are known.</summary>
        private void RequireTypeDeclaration(AloeToken name)
        {
            if (!_typeDeclarations.TryGetValue(name.Lexeme, out var position) || _collectedTypeEnds.ContainsKey(position))
                return;
            if (_collectingTypes.Contains(position))
                throw Error(name, InheritanceCycleMessage(name));
            CollectTypeDeclaration(ref position);
        }

        private static string InheritanceCycleMessage(AloeToken name)
            => $"'{name.Lexeme}' cannot inherit from itself, directly or through other types.";
    }
}
