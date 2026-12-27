using Aloe.CommonLib.Constants;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib;

public sealed partial class AloeCompiler
{
    // Decision 0122: `super(arguments);` as the first statement of a class constructor.
    private sealed partial class Parser
    {
        private const string SuperPlace = "'super(arguments);' can be written only as the first statement of a class constructor.";

        private bool IsSuper(AloeToken token) => token is { Kind: TokenKind.Keyword, Lexeme: "super" };

        private bool CallsBaseConstructor(ClassSignature classInfo)
            => classInfo.Constructor is { } constructor && IsSuper(TokenAt(constructor.BodyStart));

        private ClassSignature? BaseClass(ClassSignature classInfo)
            => classInfo.BaseClassName is { } name && _classes.TryGetValue(name, out var baseClass) ? baseClass : null;

        private bool NeedsBaseArguments(ClassSignature classInfo)
            => !CallsBaseConstructor(classInfo) && BaseClass(classInfo)?.Constructor?.Parameters.Count > 0;

        /// <summary>Everything that runs before the constructor of the class: the base classes from the root, then its own
        /// field initializers. A constructor with super(...) does all of this itself.</summary>
        private void EmitBeforeConstructor(ClassSignature classInfo, int objectSlot, AloeToken token)
        {
            if (CallsBaseConstructor(classInfo)) return;
            if (NeedsBaseArguments(classInfo))
                throw MissingSuper(classInfo, token);
            if (BaseClass(classInfo) is { } baseClass)
            {
                EmitBeforeConstructor(baseClass, objectSlot, token);
                if (baseClass.Constructor != null)
                {
                    Emit(EnumOpcode.LoadLocal, objectSlot);
                    Emit(EnumOpcode.Call, baseClass.Constructor.Index);
                }
            }
            EmitClassFieldInitializers(classInfo, objectSlot);
        }

        private AloeCompileException MissingSuper(ClassSignature classInfo, AloeToken token)
            => Error(token, $"The constructor of base class '{classInfo.BaseClassName}' has parameters: the constructor of '{classInfo.Name}' must start with 'super(arguments);'.");

        private void RequireBaseArguments()
        {
            if (CompletionValue != null) return; // the class may still be being typed
            for (var position = 0; TokenAt(position).Kind != TokenKind.EndOfFile; position++)
                if (TokenAt(position) is { Kind: TokenKind.Keyword, Lexeme: "class" } &&
                    _classes.TryGetValue(TokenAt(position + 1).Lexeme, out var classInfo) &&
                    classInfo.Constructor == null && NeedsBaseArguments(classInfo))
                    throw MissingSuper(classInfo, TokenAt(position + 1));
        }

        // At the first token of the body of a function.
        private void CompileBaseConstructorCall(FunctionSignature function)
        {
            if (function is not { IsConstructor: true, DeclaringClass: { } className } || !_classes.TryGetValue(className, out var classInfo) || classInfo.IsTask)
                return;
            if (!IsSuper(Current))
            {
                if (!NeedsBaseArguments(classInfo)) return;
                var construct = _position;
                while (TokenAt(construct).Lexeme != "construct") construct--;
                throw MissingSuper(classInfo, TokenAt(construct));
            }

            var super = Advance();
            if (BaseClass(classInfo) is not { } baseClass)
                throw Error(super, $"Class '{classInfo.Name}' has no base class, so it cannot call super(...).");
            var parameters = baseClass.Constructor?.Parameters ?? Array.Empty<ParameterSignature>();
            Expect(TokenKind.LParen);
            var argumentsStart = _position;
            var codeStart = _code.Count;
            var count = 0;
            while (!Check(TokenKind.RParen))
            {
                if (count == parameters.Count)
                    throw Error(Current, $"Constructor '{baseClass.Name}' received too many arguments.");
                var argumentToken = Current;
                var expressionStart = _code.Count;
                var parameter = parameters[count++];
                var actualType = ParseExpectedExpression(parameter.Type, parameter.ClassName);
                var actualClassName = _lastExpressionClassName;
                actualType = AdaptByteLiteral(argumentToken, parameter.Type, actualType, expressionStart);
                RequireAssignable(argumentToken, parameter.Type, actualType, parameter.ClassName, actualClassName);
                if (!Check(TokenKind.Comma)) break;
                Advance();
                if (Check(TokenKind.RParen))
                    throw Error(Current, "Expected an argument after the comma.");
            }
            Expect(TokenKind.RParen);
            if (count != parameters.Count)
                throw Error(super, $"Constructor '{baseClass.Name}' expects {parameters.Count} arguments, found {count}.");
            // Slot 0 is this: also calls of own methods without "this." read it.
            if (_code.Skip(codeStart).Any(instruction => instruction.Opcode == EnumOpcode.LoadLocal && instruction.Operand0 == 0))
            {
                var place = Enumerable.Range(argumentsStart, _position - argumentsStart).FirstOrDefault(index => TokenAt(index).Lexeme == "this", argumentsStart);
                throw Error(TokenAt(place), "The arguments of super(...) cannot use this or instance members: the object is not initialized yet.");
            }
            Expect(TokenKind.Semicolon);

            var slots = new int[count];
            for (var index = count - 1; index >= 0; index--)
            {
                slots[index] = _nextLocalSlot++;
                if (_forWasm) DeclareWasmTemp(slots[index], parameters[index].Type, parameters[index].ClassName);
                Emit(EnumOpcode.StoreLocal, slots[index]);
            }
            EmitBeforeConstructor(baseClass, 0, super);
            if (baseClass.Constructor != null)
            {
                Emit(EnumOpcode.LoadLocal, 0);
                foreach (var slot in slots) Emit(EnumOpcode.LoadLocal, slot);
                Emit(EnumOpcode.Call, baseClass.Constructor.Index);
            }
            EmitClassFieldInitializers(classInfo, 0);
        }
    }
}
