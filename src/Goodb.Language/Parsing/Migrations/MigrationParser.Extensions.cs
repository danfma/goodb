using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.DatabaseExtensions;

namespace Goodb.SourceGeneration.Parsing.Migrations;

// The statements about extensions of PostgreSQL (043).
internal sealed partial class MigrationParser
{
    // ( "create" | "alter" ) "postgres" "::" "extension" name [ "@schema" "(" string ")" ] ";"
    private ExtensionStatement? ReadExtensionSchema(string verb, LocationInfo location)
    {
        var named = ExtensionWord.ReadName(_tokens);
        var (after, _) = LineAnnotations.ReadFollowing(_tokens);
        var label = named is { } read ? read.Name.Value : "…";
        var schema = ExtensionWord.ReadSchema(_tokens, label, after, out var isRefused);
        ExpectEnd();

        if (named is not { } extension || isRefused)
        {
            return null;
        }

        var name = new DeclarationName(null, extension.Name, extension.Location);

        if (verb == "create")
        {
            return new CreateExtension(
                name,
                schema?.Value ?? DatabaseExtension.DefaultSchema,
                location
            );
        }

        if (schema is { } moved)
        {
            return new AlterExtension(name, moved, location);
        }

        _tokens.Report(
            DiagnosticDescriptors.MigrationSyntaxError,
            extension.Location,
            $"'alter postgres::extension {extension.Name.Value}' says the schema to move it to, as '@schema(\"…\")'"
        );

        return null;
    }

    // ( "keep" | "restore" | "drop" ) "postgres" "::" "extension" name ";"
    private ExtensionStatement? ReadExtensionDisposal(string verb, LocationInfo location)
    {
        var named = ExtensionWord.ReadName(_tokens);
        ExpectEnd();

        if (named is not { } extension)
        {
            return null;
        }

        var name = new DeclarationName(null, extension.Name, extension.Location);

        return verb switch
        {
            "keep" => new KeepExtension(name, location),
            "restore" => new RestoreExtension(name, location),
            _ => new DropExtension(name, location),
        };
    }
}
