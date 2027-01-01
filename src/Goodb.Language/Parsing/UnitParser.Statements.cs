using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

// The body of a mutation: its commands in the order they run, bound with 'with' or not, and its blocks 'atomic' (070).
internal sealed partial class UnitParser
{
    private const string AtomicWord = "atomic";

    // body := statement* (command | block) '}'. The last command is the mutation, with those before it. Null after
    // reporting why the unit cannot be taken.
    private CommandModel? ParseBody(string name, List<QueryParameter> parameters)
    {
        var body = new MutationBody(name, parameters);

        while (true)
        {
            if (ParseStatement(body, block: null) is not { } isBound)
            {
                return null;
            }

            EndMutationStatement();

            // What a 'with' binds is for a command that follows it.
            if (isBound)
            {
                continue;
            }

            if (Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile)
            {
                break;
            }

            if (!RequireStatement())
            {
                return null;
            }
        }

        Expect(TokenKind.RightBrace, "'}' to close the mutation");

        return body.IsRefused ? null : ResultOf(body);
    }

    // statement := 'with' name '=' ('(' command ')' | block) | block | command. Whether it was a 'with', or null.
    private bool? ParseStatement(MutationBody body, AtomicBlock? block)
    {
        if (block is null)
        {
            ExpectAtCursor("with", AtomicWord);
        }
        else
        {
            ExpectAtCursor("with");
        }

        if (IsKeyword("with"))
        {
            return ParseBoundStatement(body, block) ? true : null;
        }

        if (IsAtomicBlock())
        {
            return ParseAtomicBlock(body, block) ? false : null;
        }

        if (ParseCommandCore(body.Name, body.Parameters) is not { } command)
        {
            return null;
        }

        body.Commands.Add(new PrecedingCommand(Binding: null, command with { Block = block }));

        return false;
    }

    // Each binding runs as its own statement; its result is referable downstream by name (WithRef value).
    private bool ParseBoundStatement(MutationBody body, AtomicBlock? block)
    {
        _pos++; // 'with'

        if (Current.Kind != TokenKind.Identifier || IsReserved(Current.Text))
        {
            Error($"expected a binding name after 'with' but found '{Describe(Current)}'");
            return false;
        }

        var bindingName = Current.Text;
        var bindingLocation = LocationOf(Current);
        RefuseReservedName(Current);

        RefuseRepeatedName(
            Current,
            isParameter: _declared.Any(x => x.Name == bindingName),
            isBinding: !_declaredBindingNames.Add(bindingName)
        );

        CheckBindingName(Current);
        _said?.Declare(Current, NameKind.Binding);
        var bindingStart = _pos;
        _pos++;

        if (!Expect(TokenKind.Equals, "'=' after the with-binding name"))
        {
            return false;
        }

        if (block is null)
        {
            ExpectAtCursor(AtomicWord);
        }

        var isBlock = IsAtomicBlock();
        var start = body.Commands.Count;

        var isRead = isBlock
            ? ParseBoundBlock(body, block, bindingName)
            : ParseBoundCommand(body, block, bindingName, bindingLocation);

        if (!isRead)
        {
            return false;
        }

        if (isBlock && !NameLastCommand(body, start, bindingName, bindingLocation))
        {
            return false;
        }

        Cover(_tokens[bindingStart], bindingStart);
        _said?.Introduce(_tokens[bindingStart], NameKind.Binding);
        _bindingNames.Add(bindingName);

        return true;
    }

    private bool ParseBoundCommand(
        MutationBody body,
        AtomicBlock? block,
        string bindingName,
        LocationInfo bindingLocation
    )
    {
        if (!Expect(TokenKind.LeftParen, "'(' to open the bound command"))
        {
            return false;
        }

        _declaringBinding = bindingName;
        var bound = ParseCommandCore(bindingName, body.Parameters);
        _declaringBinding = null;

        if (bound is null || !ExpectEndOfBinding())
        {
            return false;
        }

        if (bound.Kind == CommandKind.Refresh)
        {
            RefuseBoundRefresh(bound, bindingName);

            return false;
        }

        body.Commands.Add(
            new PrecedingCommand(bindingName, bound with { Block = block }, bindingLocation)
        );

        return true;
    }

    private bool ParseBoundBlock(MutationBody body, AtomicBlock? around, string bindingName)
    {
        _declaringBlock = bindingName;
        var isRead = ParseAtomicBlock(body, around);
        _declaringBlock = null;

        return isRead;
    }

    // Asked where 'returning' names its row and the cursor stands at a member of it: whether what the command gives is
    // what the mutation gives, as no name holds it and nothing but the '}' around it follows.
    private bool GivesTheResult() =>
        _declaringBinding is null
        && _declaringBlock is null
        && _tokens
            .Skip(_pos + 3)
            .Where(x => x.Kind != TokenKind.Semicolon)
            .Take(_isInBlock ? 2 : 1)
            .All(x => x.Kind is TokenKind.RightBrace or TokenKind.EndOfFile);

    // 'with total = atomic { … }' binds what the last command of the block gives, where a 'refresh' or a call gives nothing.
    // False after reporting that no command of it does.
    private bool NameLastCommand(
        MutationBody body,
        int start,
        string binding,
        LocationInfo location
    )
    {
        // A refused block may have no command.
        if (body.Commands.Count == start)
        {
            return true;
        }

        if (IndexOfResult(body.Commands) is not { } index)
        {
            RefuseBoundRefresh(body.Commands[^1].Command, binding);

            return false;
        }

        body.Commands[index] = body.Commands[index] with
        {
            Binding = binding,
            NameLocation = location,
            NamesItsBlock = true,
        };

        return true;
    }

    // Of the command whose result is that of the block which ends the list; null where a 'refresh' ends it, and nothing before
    // that gives a result. A call that stands alone is told by its own rules, which know its declaration.
    private static int? IndexOfResult(List<PrecedingCommand> commands)
    {
        var ending = commands[^1].Command;

        if (!ending.GivesNothing)
        {
            return commands.Count - 1;
        }

        var ofBlock = commands.FindAll(x => x.Command.Block == ending.Block);
        var last = commands.FindLastIndex(x => x.Command.Block == ending.Block && GivesAResult(x));

        if (last >= 0 && HeldBeforeARefresh(ofBlock) is null)
        {
            return last;
        }

        return ending.Kind == CommandKind.Call ? commands.Count - 1 : null;
    }

    // What gives nothing leaves the result to the command before it, so the mutation gives what the last one does that
    // gives something and that no 'with' holds; the others follow it. Null after reporting that a 'with' binds a value
    // that only a 'refresh' follows, which takes none.
    private CommandModel? ResultOf(MutationBody body)
    {
        if (HeldBeforeARefresh(body.Commands) is { } binding)
        {
            RefuseRefresh(
                body.Commands[^1].Command,
                $"nothing uses '{binding}': a 'refresh' takes no value, so write a command that does, or the one of '{binding}' without 'with'"
            );

            return null;
        }

        var last = body.Commands.FindLastIndex(GivesAResult);
        var terminal = last < 0 ? body.Commands.Count - 1 : last;

        return body.Commands[terminal].Command with
        {
            Preceding = new EquatableArray<PrecedingCommand>([.. body.Commands.Take(terminal)]),
            Following = new EquatableArray<PrecedingCommand>([.. body.Commands.Skip(terminal + 1)]),
        };
    }

    private static bool GivesAResult(PrecedingCommand command) =>
        command.Binding is null && !command.Command.GivesNothing;

    // block := 'atomic' ('(' 'mode' ':' text ')')? '{' statement* command '}'
    private bool ParseAtomicBlock(MutationBody body, AtomicBlock? around)
    {
        var keyword = Current;
        _pos++; // 'atomic'

        if (around is not null)
        {
            Refuse(body, DiagnosticDescriptors.NestedAtomicBlock, keyword);
        }

        if (
            ParseAtomicMode(body) is not { } mode
            || !Expect(TokenKind.LeftBrace, "'{' to open the block")
        )
        {
            return false;
        }

        _said?.Declare(keyword, NameKind.AtomicBlock);
        _said?.Describe(keyword, AtomicModeWords.WordOf(mode));

        var block = new AtomicBlock(body.Blocks++, mode);
        var seenAround = _bindingNames.ToList();
        var saidAround = _said?.Snapshot();

        _isInBlock = true;
        var read = ParseBlockStatements(body, block);
        _isInBlock = false;

        if (read is not { } endsInCommand)
        {
            return false;
        }

        if (IsAtCursor || (Current.Kind == TokenKind.RightBrace && !endsInCommand))
        {
            Refuse(body, DiagnosticDescriptors.AtomicBlockWithoutCommand, keyword);
        }

        // A name bound inside of the block is not seen after it.
        _bindingNames.Clear();
        _bindingNames.UnionWith(seenAround);

        if (saidAround is not null)
        {
            _said?.Restore(saidAround);
        }

        return Expect(TokenKind.RightBrace, "'}' to close the block");
    }

    // The statements up to the '}' of a block. Whether the last is a command, or null after a syntax error.
    private bool? ParseBlockStatements(MutationBody body, AtomicBlock block)
    {
        var first = body.Commands.Count;
        var endsInCommand = false;

        while (Current.Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile))
        {
            if (Current.Kind == TokenKind.Semicolon)
            {
                _pos++;
                continue;
            }

            if (body.Commands.Count > first && !RequireStatement())
            {
                return null;
            }

            if (ParseStatement(body, block) is not { } isBound)
            {
                return null;
            }

            EndMutationStatement();
            endsInCommand = !isBound;
        }

        return endsInCommand;
    }

    // Ends a command, 'with' binding, or 'atomic' block in a mutation (090): two on one line require ';'.
    private void EndMutationStatement()
    {
        if (Current.Kind == TokenKind.Semicolon)
        {
            while (Current.Kind == TokenKind.Semicolon)
            {
                _pos++;
            }

            return;
        }

        if (
            Current.Kind is TokenKind.RightBrace or TokenKind.EndOfFile
            || IsAtCursor
            || (_pos > 0 && ItemEnd.IsNewLine(_tokens[_pos - 1], Current))
        )
        {
            return;
        }

        if (CommandHere() is not null || IsCallHere() || IsKeyword("with") || IsAtomicBlock())
        {
            _diagnostics.Add(ItemEnd.MissingSeparator(_filePath, _tokens[_pos - 1], Current));
        }
    }

    // The mode that is written, or the default. Null after a syntax error.
    private AtomicMode? ParseAtomicMode(MutationBody body)
    {
        if (!ConsumeToken(TokenKind.LeftParen))
        {
            return AtomicMode.Transaction;
        }

        CursorHere?.Expects(new ExpectedArgumentLabel("mode"));

        if (!IsKeyword("mode"))
        {
            Error($"expected 'mode:' but found '{Describe(Current)}'");
            return null;
        }

        _said?.Word(Current, NameKind.ArgumentName);
        _pos++;

        if (!Expect(TokenKind.Colon, "':' after 'mode'"))
        {
            return null;
        }

        CursorHere?.Expects(new ExpectedAtomicMode());

        var written = Current;
        var mode = AtomicModeWords.Of(written);

        if (mode is null)
        {
            Refuse(
                body,
                DiagnosticDescriptors.UnknownAtomicMode,
                written,
                written.Kind == TokenKind.String ? $"\"{written.Text}\"" : Describe(written)
            );
        }

        if (
            written.Kind is not (TokenKind.RightParen or TokenKind.LeftBrace or TokenKind.EndOfFile)
        )
        {
            _pos++;
        }

        return Expect(TokenKind.RightParen, "')' to close the mode")
            ? mode ?? AtomicMode.Transaction
            : null;
    }

    // Whether another command, 'with' or block starts here, after reporting what stands there instead.
    private bool RequireStatement()
    {
        if (
            CommandHere() is not null
            || IsCallHere()
            || IsKeyword("with")
            || IsAtomicBlock()
            || IsAtCursor
        )
        {
            return true;
        }

        if (!RefuseQueryClauseOfCommand())
        {
            ErrorWhereClauseMayStart(
                $"unexpected '{Describe(Current)}' after a command of the mutation"
            );
        }

        return false;
    }

    // A word of its own only where a command starts and '{' or '(' follows it.
    private bool IsAtomicBlock() =>
        IsKeyword(AtomicWord) && Peek().Kind is TokenKind.LeftBrace or TokenKind.LeftParen;

    private bool RefuseAtomicBlockOfQuery()
    {
        if (!IsAtomicBlock())
        {
            return false;
        }

        _diagnostics.Add(Located(DiagnosticDescriptors.AtomicBlockInQuery, Current));

        return true;
    }

    // Said, and read on, so that one refusal does not bring others: the unit is dropped at its end.
    private void Refuse(
        MutationBody body,
        DiagnosticDescriptor descriptor,
        Token token,
        params string[] details
    )
    {
        _diagnostics.Add(Located(descriptor, token, details));
        body.IsRefused = true;
    }

    // The commands of a mutation as they are read.
    private sealed class MutationBody(string name, List<QueryParameter> parameters)
    {
        public string Name => name;

        public List<QueryParameter> Parameters => parameters;

        public List<PrecedingCommand> Commands { get; } = [];

        public int Blocks { get; set; }

        public bool IsRefused { get; set; }
    }
}
