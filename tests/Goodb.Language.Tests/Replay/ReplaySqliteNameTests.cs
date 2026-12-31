using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// Feature 095: the replay of a project of SQLite alone takes what its build takes.
public sealed class ReplaySqliteNameTests
{
    private const string Named = """
        create module app
        create entity A { id: Int @primary; c: String @unique(name: "uq") }
        create entity B { id: Int @primary; c: String @unique(name: "uq") }
        """;

    private const string Kept = """
        create module app
        create entity A { id: Int @primary; c: String @unique(name: "uq") }
        """;

    private const string BesideKept = """
        module app
        keep entity A
        create entity B { id: Int @primary; c: String @unique(name: "uq") }
        """;

    private const string Renamed = """
        create module app
        create @table("items") entity A { id: Int @primary }
        """;

    [Test]
    public async Task Two_tables_may_each_have_a_constraint_of_one_name()
    {
        await Assert.That(Replayed.Said(Replayed.Run(TargetDatabase.Sqlite, Named))).IsEqualTo("");

        await Assert.That(Replayed.Said(Named)).Contains("ORM032");
    }

    [Test]
    public async Task A_kept_table_holds_the_names_of_its_constraints_for_itself()
    {
        await Assert
            .That(Replayed.Said(Replayed.Run(TargetDatabase.Sqlite, Kept, BesideKept)))
            .IsEqualTo("");

        await Assert.That(Replayed.Said(Kept, BesideKept)).Contains("ORM032");
    }

    // SQLite has one set of names, where the table of a kept entity still is.
    [Test]
    [Arguments(Kept, "app.A")]
    [Arguments(Renamed, "items")]
    public async Task The_table_of_a_kept_entity_still_holds_its_name(string history, string index)
    {
        var later = $$"""
            module app
            keep entity A
            create entity B { id: Int @primary; c: String @index(name: "{{index}}") }
            """;

        var said = Replayed.Said(Replayed.Run(TargetDatabase.Sqlite, history, later));

        await Assert.That(said).Contains("ORM032");
    }

    // The 63 bytes that PostgreSQL keeps of a name.
    private const string Long = "n23456789012345678901234567890123456789012345678901234567890123";

    // Limits of PostgreSQL alone, in a file and between two of its statements.
    [Test]
    [Arguments("create module app @schema(\"goodb\")\ncreate entity A { id: Int @primary }")]
    [Arguments(
        "create module app\ncreate @table(\"a\", schema: \"goodb\") entity A { id: Int @primary }"
    )]
    [Arguments("create module app\ncreate function far(x: Int): Int = \"" + Long + "a\"")]
    [Arguments("create module app\ncreate entity A { id: Int @primary; j: JsonText @index }")]
    [Arguments(
        "create module app\ncreate entity A { id: Int @primary; one: Int @column(\""
            + Long
            + "a\") }\nalter entity A { add two: Int? @column(\""
            + Long
            + "b\") }"
    )]
    [Arguments(
        "create module app\ncreate entity A { id: Int @primary; one: Int @column(\""
            + Long
            + "a\") }\nalter entity A { keep one; add two: Int? @column(\""
            + Long
            + "b\") }"
    )]
    [Arguments(
        "create module app\ncreate entity A { id: Int @primary; one: Int @column(\""
            + Long
            + "a\"); two: Int @column(\""
            + Long
            + "b\") }\nkeep entity A"
    )]
    [Arguments(
        "create module app\ncreate session operator_id: Int\ncreate entity A { id: Int @primary; rules { postgres::policy(id == session::operator_id); postgres::policy(true, to: \""
            + Long
            + "a\") } }"
    )]
    public async Task A_history_of_SQLite_alone_meets_no_limit_of_PostgreSQL(string migration)
    {
        await Assert
            .That(Replayed.Said(Replayed.Run(TargetDatabase.Sqlite, migration)))
            .IsEqualTo("");

        await Assert.That(Replayed.Said(migration)).IsNotEqualTo("");

        await Assert
            .That(Replayed.Said(Replayed.Run(TargetDatabase.PostgreSql, migration)))
            .IsNotEqualTo("");
    }

    // SQLite ignores the case of a name of any length.
    [Test]
    public async Task Two_members_on_one_column_are_still_refused()
    {
        const string migration =
            "create module app\ncreate entity A { id: Int @primary; one: Int @column(\""
            + Long
            + "a\") }\n"
            + "alter entity A { add two: Int? @column(\""
            + Long
            + "A\") }";

        await Assert
            .That(Replayed.Said(Replayed.Run(TargetDatabase.Sqlite, migration)))
            .Contains("is that of 'one'");
    }
}
