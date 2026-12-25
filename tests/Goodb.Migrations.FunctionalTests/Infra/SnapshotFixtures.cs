using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations.FunctionalTests.Infra;

/// <summary>DB-free snapshot fixtures, and a throwaway directory to write a migration chain in.</summary>
public static class SnapshotFixtures
{
    private static readonly string[] NameColumns = ["name"];

    /// <summary>A throwaway migrations directory unique to a test.</summary>
    public static string NewMigrationsDir() =>
        Path.Combine(Path.GetTempPath(), "goodb_fmig_" + Guid.NewGuid().ToString("N"));

    // --- snapshot fixtures ---

    public static SchemaSnapshot V1(string schema) =>
        Snap(
            schema,
            new TableSnapshot(
                schema,
                "todo",
                new[]
                {
                    new ColumnSnapshot("id", "Uuid", true, true, null),
                    new ColumnSnapshot("title", "String", true, false, null),
                },
                Array.Empty<ConstraintSnapshot>()
            )
        );

    public static SchemaSnapshot V2(string schema) =>
        Snap(
            schema,
            new TableSnapshot(
                schema,
                "todo",
                new[]
                {
                    new ColumnSnapshot("id", "Uuid", true, true, null),
                    new ColumnSnapshot("title", "String", true, false, null),
                    new ColumnSnapshot("done", "Bool", true, false, null),
                },
                Array.Empty<ConstraintSnapshot>()
            ),
            new TableSnapshot(
                schema,
                "todo_list",
                new[]
                {
                    new ColumnSnapshot("id", "Uuid", true, true, null),
                    new ColumnSnapshot("name", "String", true, false, null),
                },
                new[]
                {
                    new ConstraintSnapshot(
                        ConstraintSnapshotKind.Unique,
                        "todo_list_name_key",
                        NameColumns,
                        null
                    ),
                }
            )
        );

    /// <summary>Books and authors; linked, books have a foreign key and authors a name.</summary>
    public static SchemaSnapshot Library(string schema, bool linked)
    {
        var id = new ColumnSnapshot("id", "Int", true, true, null);
        var name = new ColumnSnapshot("name", "String", false, false, null);
        var authorId = new ColumnSnapshot("author_id", "Int", true, false, null);

        return Snap(
            schema,
            new TableSnapshot(schema, "author", linked ? [id, name] : [id], []),
            new TableSnapshot(
                schema,
                "book",
                [id, authorId],
                linked ? [ForeignKey("book_author_id_fkey", "author_id", schema, "author")] : []
            )
        );
    }

    /// <summary>The library after books stopped naming an author.</summary>
    public static SchemaSnapshot Unrelated(string schema)
    {
        var id = new ColumnSnapshot("id", "Int", true, true, null);
        var name = new ColumnSnapshot("name", "String", false, false, null);

        return Snap(
            schema,
            new TableSnapshot(schema, "author", [id, name], []),
            new TableSnapshot(schema, "book", [id], [])
        );
    }

    /// <summary>Two tables that refer to each other.</summary>
    public static SchemaSnapshot Teams(string schema)
    {
        var id = new ColumnSnapshot("id", "Int", true, true, null);

        return Snap(
            schema,
            new TableSnapshot(
                schema,
                "player",
                [id, new ColumnSnapshot("team_id", "Int", true, false, null)],
                [ForeignKey("player_team_id_fkey", "team_id", schema, "team")]
            ),
            new TableSnapshot(
                schema,
                "team",
                [id, new ColumnSnapshot("captain_id", "Int", false, false, null)],
                [ForeignKey("team_captain_id_fkey", "captain_id", schema, "player")]
            )
        );
    }

    public static SchemaSnapshot Nothing(string schema) => Snap(schema);

    private static ConstraintSnapshot ForeignKey(
        string name,
        string column,
        string schema,
        string table
    ) =>
        new(ConstraintSnapshotKind.ForeignKey, name, [column], null)
        {
            References = new(schema, table, "id"),
        };

    private static SchemaSnapshot Snap(string schema, params TableSnapshot[] tables) =>
        new(1, new List<string> { schema }, tables);
}
