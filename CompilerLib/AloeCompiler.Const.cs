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

        /// <summary>A struct field assignment, delete and unbox change the variable itself, so a captured variable rejects them (decision 0094).</summary>
        private void RequireMutableVariable(AloeToken position, LocalInfo local)
        {
            if (!_immutableLocalSlots.Contains(local.Slot)) return;
            // A with block reaches the variable without its name.
            var name = _scopes.SelectMany(scope => scope).First(entry => entry.Value.Slot == local.Slot).Key;
            throw Error(position, $"Cannot write to const local '{name}'.");
        }
    }
}
