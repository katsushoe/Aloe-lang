using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    private sealed partial class Parser
    {
        // Slots are unique within a function, including expired lexical scopes.
        private readonly HashSet<int> _immutableLocalSlots = new();

        private void RequireMutableLocal(AloeToken name, LocalInfo local)
        {
            if (_immutableLocalSlots.Contains(local.Slot))
                throw Error(name, $"Cannot write to const local '{name.Lexeme}'.");
        }

        /// <summary>A struct field assignment stores the changed struct in its variable, so a captured struct rejects it (decision 0094).</summary>
        private void RequireMutableStruct(AloeToken member, LocalInfo root)
        {
            if (!_immutableLocalSlots.Contains(root.Slot)) return;
            // A with block reaches the variable without its name.
            var name = _scopes.SelectMany(scope => scope).First(entry => entry.Value.Slot == root.Slot).Key;
            throw Error(member, $"Cannot write to const local '{name}'.");
        }
    }
}
