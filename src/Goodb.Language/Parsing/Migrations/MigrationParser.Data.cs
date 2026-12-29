using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Migrations;

// The data statements, which the parser of mutations reads over the tokens of this one (031, "Data statements").
internal sealed partial class MigrationParser
{
    private DataStatement? ReadData()
    {
        var keyword = _tokens.Current;
        var location = _tokens.LocationOf(keyword);
        _units ??= UnitParser.OverMigration(_tokens.FilePath, _text, _tokens.Tokens);
        var read = _units.ReadData(_tokens.Position);

        if (read.Command is not { } command)
        {
            foreach (var diagnostic in read.Diagnostics)
            {
                _diagnostics.Add(AsOfADataStatement(diagnostic));
            }

            SkipData();

            return null;
        }

        _tokens.MoveTo(read.End);
        ExpectEndOfData();

        return new DataStatement(command, location);
    }

    // A statement that ends in '}' takes an optional ';', and any other ends in ';'.
    private void ExpectEndOfData()
    {
        if (_tokens.Previous.Kind == TokenKind.RightBrace)
        {
            _tokens.Accept(TokenKind.Semicolon);

            return;
        }

        ExpectEnd();
    }

    // Past the statement that could not be read: its ';', or the '}' that closes its last block.
    private void SkipData()
    {
        _tokens.Advance();
        var depth = 0;

        while (!_tokens.IsAtEnd)
        {
            var token = _tokens.Current;

            if (depth == 0 && StartsAnotherStatement(token))
            {
                return;
            }

            _tokens.Advance();

            depth += token.Kind switch
            {
                TokenKind.LeftBrace => 1,
                TokenKind.RightBrace => -1,
                _ => 0,
            };

            if (depth == 0 && token.Kind == TokenKind.Semicolon)
            {
                return;
            }

            if (depth <= 0 && token.Kind == TokenKind.RightBrace && !GoesOn())
            {
                _tokens.Accept(TokenKind.Semicolon);

                return;
            }
        }
    }

    // What may follow the block of a statement and still be of it.
    private bool GoesOn() => _tokens.IsKeyword("on") || _tokens.IsKeyword("returning");

    // A word that begins a statement, at the start of its line.
    private bool StartsAnotherStatement(Token token) =>
        token.Kind == TokenKind.Identifier
        && token.Line != _tokens.Previous.Line
        && System.Array.IndexOf(StatementWords, token.Text) >= 0;

    // What cannot be read is ORM230 (or ORM655/ORM656), as in the rest of a migration; what a mutation refuses besides
    // is ORM239.
    private static DiagnosticInfo AsOfADataStatement(DiagnosticInfo diagnostic) =>
        diagnostic.Descriptor == DiagnosticDescriptors.SyntaxError
        || diagnostic.Descriptor == DiagnosticDescriptors.MissingItemSeparator
        || diagnostic.Descriptor == DiagnosticDescriptors.CommaBetweenItems
        || !diagnostic.IsError
            ? diagnostic
            : DataStatementProblem(diagnostic);

    private static DiagnosticInfo DataStatementProblem(DiagnosticInfo diagnostic) =>
        new(
            DiagnosticDescriptors.DataStatementDoesNotCompile,
            diagnostic.Location,
            new EquatableArray<string>([diagnostic.Message])
        );
}
