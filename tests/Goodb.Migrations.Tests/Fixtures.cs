using System.Collections.Generic;
using Goodb.Abstractions.Migrations;

namespace Goodb.Migrations.Tests;

/// <summary>Hand-built schema snapshots for deterministic, DB-free diff/render/artifact tests.</summary>
internal static class Fixtures
{
    public static ColumnSnapshot Col(
        string name,
        string type = "String",
        bool notNull = true,
        bool pk = false,
        string? def = null
    ) => new(name, type, notNull, pk, def);

    public static ConstraintSnapshot Unique(string name, params string[] cols) =>
        new(ConstraintSnapshotKind.Unique, name, cols, null);

    public static ConstraintSnapshot ForeignKey(
        string name,
        string column,
        string schema,
        string table,
        string referenced = "id"
    ) =>
        new(ConstraintSnapshotKind.ForeignKey, name, [column], null)
        {
            References = new(schema, table, referenced),
        };

    public static TableSnapshot Table(
        string schema,
        string name,
        IReadOnlyList<ColumnSnapshot> cols,
        IReadOnlyList<ConstraintSnapshot>? cons = null
    ) => new(schema, name, cols, cons ?? new List<ConstraintSnapshot>());

    public static SchemaSnapshot Snapshot(params TableSnapshot[] tables)
    {
        var schemas = new List<string>();
        foreach (var t in tables)
        {
            if (t.Schema is not null && !schemas.Contains(t.Schema))
            {
                schemas.Add(t.Schema);
            }
        }

        return new SchemaSnapshot(1, schemas, tables);
    }

    /// <summary>Books that name their author, as the schema was recorded before foreign keys.</summary>
    public static SchemaSnapshot Library(bool foreignKeys = true) =>
        Snapshot(
            Table("lib", "author", [Col("id", "Int", pk: true)]),
            Table(
                "lib",
                "book",
                [Col("id", "Int", pk: true), Col("author_id", "Int")],
                foreignKeys
                    ? [ForeignKey("book_author_id_fkey", "author_id", "lib", "author")]
                    : null
            )
        );

    /// <summary>Two tables that refer to each other.</summary>
    public static SchemaSnapshot Teams() =>
        Snapshot(
            Table(
                "lib",
                "player",
                [Col("id", "Int", pk: true), Col("team_id", "Int")],
                [ForeignKey("player_team_id_fkey", "team_id", "lib", "team")]
            ),
            Table(
                "lib",
                "team",
                [Col("id", "Int", pk: true), Col("captain_id", "Int", notNull: false)],
                [ForeignKey("team_captain_id_fkey", "captain_id", "lib", "player")]
            )
        );

    /// <summary>v1: a single todo table (id pk, title).</summary>
    public static SchemaSnapshot TodoV1() =>
        Snapshot(
            Table("todo", "todo", new[] { Col("id", "Uuid", pk: true), Col("title", "String") })
        );

    /// <summary>v2: adds a "done" bool column to todo + a new "todo_list" table.</summary>
    public static SchemaSnapshot TodoV2() =>
        Snapshot(
            Table(
                "todo",
                "todo",
                new[] { Col("id", "Uuid", pk: true), Col("title", "String"), Col("done", "Bool") }
            ),
            Table(
                "todo",
                "todo_list",
                new[] { Col("id", "Uuid", pk: true), Col("name", "String") },
                new[] { Unique("todo_list_name_key", "name") }
            )
        );
}
