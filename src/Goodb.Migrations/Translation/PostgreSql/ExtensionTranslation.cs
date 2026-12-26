using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation.PostgreSql;

/// <summary>The changes that a statement about an extension makes to a database of PostgreSQL (043).</summary>
internal static class ExtensionTranslation
{
    public static IReadOnlyList<DatabaseChange> Of(
        ExtensionStatement statement,
        SchemaState before,
        IReadOnlyList<string> laterSchemas
    )
    {
        var name = statement.Extension.Name;

        return statement switch
        {
            CreateExtension x => [new ActivateExtension(name, x.Schema, laterSchemas)],
            AlterExtension x => [new MoveExtension(name, x.Schema, laterSchemas)],
            DropExtension => [new RemoveExtension(name, SchemaBefore(before, name))],
            // What is kept stays as it is, and what comes back is there.
            _ => [],
        };
    }

    private static string SchemaBefore(SchemaState before, string name) =>
        before.Extensions.First(x => x.Name == name).Schema;
}
