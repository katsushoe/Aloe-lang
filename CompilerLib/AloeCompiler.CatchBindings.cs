using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        /// <summary>
        /// Whether catch (name) names the caught exception (decision 0119). The name of a type, or one that starts
        /// with an uppercase letter, is a type, so that a misspelled exception type does not catch everything.
        /// </summary>
        private bool IsCatchBindingName(string name)
            => !char.IsUpper(name[0]) && !_exceptionTypes.ContainsKey(name) && !IsClassOrInterface(name) &&
               !_structs.ContainsKey(name) && !_enumMembers.ContainsKey(name);

        private void AddCatchFlowBindings(int position, Dictionary<int, HashSet<string>> bindings)
        {
            if (TokenAt(position).Lexeme != "catch" || TokenAt(position + 1).Kind != TokenKind.LParen ||
                TokenAt(position + 2).Kind != TokenKind.Identifier) return;
            if (TokenAt(position + 3).Kind == TokenKind.RParen && TokenAt(position + 4).Kind == TokenKind.LBrace &&
                IsCatchBindingName(TokenAt(position + 2).Lexeme))
            {
                bindings[position + 4] = new HashSet<string>(StringComparer.Ordinal) { TokenAt(position + 2).Lexeme };
                return;
            }
            if (TokenAt(position + 3).Kind != TokenKind.Colon ||
                TokenAt(position + 4).Kind != TokenKind.Identifier || TokenAt(position + 5).Kind != TokenKind.RParen ||
                TokenAt(position + 6).Kind != TokenKind.LBrace) return;
            bindings[position + 6] = new HashSet<string>(StringComparer.Ordinal) { TokenAt(position + 2).Lexeme };
        }
    }
}
