using Goodb.PostgreSql;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>The statement of a change of an extension, which says what it asks of the database.</summary>
internal sealed record ExtensionChangeSql(ExtensionNeed Need, StatementSource Source)
    : ChangeSql(Need.Statement, Source)
{
    public static ExtensionChangeSql Of(ExtensionChange change, StatementSource source)
    {
        var action = change switch
        {
            MoveExtension => ExtensionAction.Move,
            RemoveExtension => ExtensionAction.Drop,
            _ => ExtensionAction.Activate,
        };

        return new ExtensionChangeSql(
            new ExtensionNeed(action, change.Name, change.Schema, change.LaterSchemas),
            source
        );
    }
}
