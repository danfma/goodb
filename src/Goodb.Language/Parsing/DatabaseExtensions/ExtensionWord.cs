using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.TypeExtensions;

namespace Goodb.SourceGeneration.Parsing.DatabaseExtensions;

/// <summary>
/// Reads the words that a schema and a migration write an extension with: <c>postgres::extension name @schema("…")</c>.
/// The word <c>extension</c> is not reserved, and alone before a type and a <c>{</c> it declares members (106).
/// </summary>
internal static class ExtensionWord
{
    public const string Keyword = "extension";

    /// <summary>
    /// Whether an extension is named here: <c>database::extension</c>, or <c>extension</c> without its database.
    /// </summary>
    public static bool StartsAt(TokenStream tokens) =>
        Starts(tokens.Current, tokens.Peek, tokens.PeekAt(2));

    /// <summary>
    /// Whether the database that has extensions is named here, and the cursor stands where <see cref="Keyword"/> goes.
    /// </summary>
    public static bool AwaitsItsWord(TokenStream tokens) =>
        tokens.Peek.Kind == TokenKind.DoubleColon
        && tokens.PeekAt(2).Kind == TokenKind.Cursor
        && tokens.IsKeyword(DatabaseName.PostgreSql.Value);

    /// <summary>The same, of a word and the two that follow it.</summary>
    public static bool Starts(Token first, Token second, Token third) =>
        first.Kind == TokenKind.Identifier
        && (
            second.Kind == TokenKind.DoubleColon
                ? third is { Kind: TokenKind.Identifier, Text: Keyword }
                : first.Text == Keyword
                    && second.Kind is TokenKind.Identifier or TokenKind.String
                    && !TypeExtensionSyntax.Starts(first, second, third)
        );

    /// <summary>
    /// Reads a complete top-level extension declaration (<c>postgres::extension name @schema("…")</c>) through its
    /// item end (043, 090), shared by schema parsing and unit skipping.
    /// </summary>
    public static (
        (DatabaseIdentifier Name, LocationInfo Location)? Named,
        List<Annotation> Annotations
    ) ReadDeclaration(TokenStream tokens)
    {
        var named = ReadName(tokens);
        var annotations = AnnotationReader.ReadOnSameLine(tokens);
        tokens.EndsItem(inBlock: false, startsNext: tokens.StartsItem);

        return (named, annotations);
    }

    /// <summary>
    /// Reads <c>database::extension name</c> where <see cref="StartsAt"/> holds. One that cannot be used is reported,
    /// and gives no name.
    /// </summary>
    public static (DatabaseIdentifier Name, LocationInfo Location)? ReadName(TokenStream tokens)
    {
        var database = ReadDatabase(tokens);
        tokens.Advance(); // 'extension'

        if (
            tokens.Current.Kind is not (TokenKind.Identifier or TokenKind.String)
            || (tokens.StartsNewLine && tokens.StartsStatement())
        )
        {
            tokens.Error("expected the name of the extension");

            return null;
        }

        var written = tokens.Advance();
        var location = tokens.LocationOf(written);
        tokens.Said?.Declare(written, NameKind.Extension);

        var text =
            written.Kind == TokenKind.String
                ? TextLiteral.DecodeSchema(written.Text)
                : written.Text;

        var name = DatabaseIdentifier.Read(text, out var problem);

        if (name is null)
        {
            tokens.Report(
                DiagnosticDescriptors.InvalidExtensionDeclaration,
                location,
                text,
                problem!
            );
        }
        else if (name.Value.LimitOfPostgreSql is { } limit)
        {
            tokens.ReportLimitOfPostgreSql(
                DiagnosticDescriptors.InvalidExtensionDeclaration,
                location,
                text,
                limit
            );
        }

        if (database is null)
        {
            return null;
        }

        return name is { } usable ? (usable, location) : null;
    }

    /// <summary>The schema that <c>@schema</c> gives an extension, or null when it says none or none that can be used.</summary>
    public static DatabaseIdentifier? ReadSchema(
        TokenStream tokens,
        string extension,
        IReadOnlyList<Annotation> annotations,
        out bool isRefused
    )
    {
        var declared = DeclarationAnnotations.Read(
            tokens,
            annotations,
            new AnnotationTarget(DeclarationKind.Extension, extension)
        );

        isRefused = false;

        if (declared.Schema is not { } written)
        {
            return null;
        }

        if (DatabaseIdentifier.Read(written, out var problem) is { } schema)
        {
            if (schema.LimitOfPostgreSql is { } limit)
            {
                tokens.ReportLimitOfPostgreSql(
                    DiagnosticDescriptors.InvalidExtensionDeclaration,
                    annotations[0].Location,
                    extension,
                    "in '@schema', " + limit
                );
            }

            return schema;
        }

        isRefused = true;

        tokens.Report(
            DiagnosticDescriptors.InvalidExtensionDeclaration,
            annotations[0].Location,
            extension,
            "in '@schema', " + problem
        );

        return null;
    }

    // The database that is written, when it is the one that has extensions.
    private static DatabaseName? ReadDatabase(TokenStream tokens)
    {
        if (tokens.Peek.Kind != TokenKind.DoubleColon)
        {
            RefuseDatabase(tokens, tokens.LocationOf(tokens.Current), "'extension'");

            return null;
        }

        var written = tokens.Advance();
        tokens.Advance(); // '::'
        var database = DatabaseName.Named(written.Text);

        if (database is null)
        {
            tokens.Report(
                DiagnosticDescriptors.UnknownDatabase,
                tokens.LocationOf(written),
                written.Text,
                DatabaseName.Listed()
            );

            return null;
        }

        if (database != DatabaseName.PostgreSql)
        {
            RefuseDatabase(tokens, tokens.LocationOf(written), $"'{written.Text}::extension'");

            return null;
        }

        tokens.Said?.Word(written, NameKind.Database);

        return database;
    }

    private static void RefuseDatabase(TokenStream tokens, LocationInfo location, string found) =>
        tokens.Report(DiagnosticDescriptors.ExtensionWithoutItsDatabase, location, found);
}
