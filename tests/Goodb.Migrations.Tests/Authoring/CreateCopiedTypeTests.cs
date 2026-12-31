using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// What the comment over a 'declare' says of the columns that the person's SQL has to give a new type.
public class CreateCopiedTypeTests
{
    [Test]
    public async Task A_reference_by_another_key_is_named_with_what_copies_it()
    {
        var named = Named(Rooms("String"), Rooms("String(8)"));

        await Assert
            .That(named)
            .IsEquivalentTo([
                "postgres: \"app\".\"room\".\"code\" varchar(8)",
                "postgres: \"app\".\"visit\".\"room_code\" varchar(8)",
                "postgres: \"app\".\"note\".\"visit_room_code\" varchar(8)",
                "sqlite: \"app.room\".\"code\" TEXT CHECK (length(\"code\") <= 8)",
            ]);
    }

    [Test]
    public async Task A_primary_key_is_named_with_what_copies_it()
    {
        var named = Named(Halls("String"), Halls("String(8)"));

        await Assert
            .That(named)
            .IsEquivalentTo([
                "postgres: \"app\".\"hall\".\"code\" varchar(8)",
                "postgres: \"app\".\"seat\".\"hall_id\" varchar(8)",
                "postgres: \"app\".\"ticket\".\"seat_hall_id\" varchar(8)",
                "postgres: \"app\".\"hall_tag\".\"hall_id\" varchar(8)",
                "sqlite: \"app.hall\".\"code\" TEXT CHECK (length(\"code\") <= 8)",
            ]);
    }

    [Test]
    [Arguments("scalar")]
    [Arguments("alias")]
    public async Task A_type_of_several_members_names_each_of_them(string kind)
    {
        var declaration = kind == "scalar" ? "scalar Code extending " : "alias Code = ";

        var named = Named(Coded(declaration + "String"), Coded(declaration + "String(8)"));

        await Assert
            .That(named)
            .IsEquivalentTo([
                "postgres: \"app\".\"room\".\"code\" varchar(8)",
                "postgres: \"app\".\"room\".\"previous\" varchar(8)",
                "postgres: \"app\".\"badge\".\"code\" varchar(8)",
                "postgres: \"app\".\"visit\".\"room_code\" varchar(8)",
                "sqlite: \"app.room\".\"code\" TEXT CHECK (length(\"code\") <= 8)",
                "sqlite: \"app.room\".\"previous\" TEXT CHECK (length(\"previous\") <= 8)",
                "sqlite: \"app.badge\".\"code\" TEXT CHECK (length(\"code\") <= 8)",
            ]);
    }

    // A name that the database reads is written as SQL writes it, and a renamed column says what it still is.
    [Test]
    public async Task A_renamed_column_says_what_it_was()
    {
        var named = Named(
            "module app; entity Item { id: Int @primary; a: String @column(\"order\") }",
            "module app; entity Item { id: Int @primary; a: String(8) @column(\"group\") }"
        );

        await Assert
            .That(named)
            .Contains("postgres: \"app\".\"item\".\"group\" varchar(8) (was \"order\")");
    }

    // The reference of one column has the name of a part of the key that there was.
    [Test]
    public async Task A_key_of_one_column_that_was_of_several_names_the_column_that_stays()
    {
        const string Item = "entity Item { id: Int @primary; room: Room }";

        var named = Named(
            "module app; entity Room { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } } "
                + Item,
            "module app; entity Room { tenant_id: Int; id: String @primary } " + Item
        );

        await Assert.That(named).Contains("postgres: \"app\".\"item\".\"room_id\" text");
    }

    // Between the two sides the column of the reference is the one that it had, which the 'declare' then widens.
    [Test]
    [Arguments("", "", "Enrollment { alter tenant: Region }", "student_id")]
    [Arguments(
        "alter entity Enrollment { rename student to pupil }",
        "",
        "Enrollment { alter tenant: Region }",
        "pupil_id"
    )]
    [Arguments(
        "",
        "alter entity Enrollment { rename student to pupil }",
        "Enrollment { alter note: Int }",
        null
    )]
    public async Task A_key_that_widens_between_the_two_sides_names_the_column_of_the_reference(
        string before,
        string after,
        string declared,
        string? column
    )
    {
        const string History = """
            create module school
            create entity Tenant { id: Int @primary }
            create entity Region { id: Int @primary }
            create entity Student { id: Int; tenant: Tenant; rules { primary(tenant, id) } }
            create entity Enrollment { id: Int @primary; tenant: Tenant; note: Int?; student: Student by (tenant shared, id) }
            """;

        var planned = $$"""
            module school
            alter entity Student { alter tenant: Region }
            alter entity Student { alter id: Long }
            {{before}}
            declare { alter entity {{declared}} } run { sql { SELECT 1 } }
            {{after}}
            {{(column is null ? "alter entity Enrollment { alter tenant: Region }" : "")}}
            """;

        var replay = MigrationReplay.Run(
            [
                MigrationParser.Parse("migrations/0001_m1.goml", History),
                MigrationParser.Parse("migrations/0002_m2.goml", planned),
            ],
            NamingConvention.SnakeCase,
            TargetDatabase.Every
        );

        var named = RetypedColumns.Of(
            replay.Steps,
            "migrations/0002_m2.goml",
            NamingConvention.SnakeCase,
            TargetDatabase.Every
        );

        // Before the second side, the column is as it was: the 'declare' is not told of it.
        if (column is null)
        {
            await Assert.That(named).IsEmpty();
        }
        else
        {
            await Assert
                .That(named)
                .Contains($"postgres: \"school\".\"enrollment\".\"{column}\" bigint");
        }
    }

    [Test]
    [Arguments("String(20)", "String(8)")]
    [Arguments("Decimal(10, 2)", "Decimal(10, 3)")]
    public async Task SQLite_is_told_of_the_CHECK_that_changes(string from, string to)
    {
        const string Head = "module app; entity Item { id: Int @primary; a: ";

        var named = Named(Head + from + " }", Head + to + " }");

        await Assert
            .That(named.Where(x => x.StartsWith("sqlite:", System.StringComparison.Ordinal)))
            .Count()
            .IsEqualTo(1);
    }

    [Test]
    public async Task A_project_of_PostgreSQL_alone_is_told_nothing_of_SQLite()
    {
        const string Head = "module app; entity Item { id: Int @primary; a: String";

        var history = Created([], Head + " }");
        var project = Project(Head + "(8) }");

        var text = ClosedPlan
            .Of(
                [MigrationParser.Parse("migrations/0001_m1.goml", history)],
                Replayed(history),
                SchemaShape.Of(
                    project.Modules,
                    NamingConvention.SnakeCase,
                    TargetDatabase.PostgreSql
                ),
                NamingConvention.SnakeCase,
                project.Extensions,
                TargetDatabase.PostgreSql
            )
            .Text;

        await Assert.That(text).Contains("#   postgres: ");
        await Assert.That(text).DoesNotContain("#   sqlite:");
    }

    [Test]
    public async Task A_project_of_SQLite_alone_is_told_nothing_of_PostgreSQL()
    {
        const string Head = "module app; entity Item { id: Int @primary; a: String";

        var text = CreatedFor(TargetDatabase.Sqlite, [Created([], Head + " }")], Head + "(8) }");

        await Assert.That(text).Contains("#   sqlite: ");
        await Assert.That(text).DoesNotContain("#   postgres:");
    }

    // What 'create' writes itself takes its copies along, and asks nothing of a person.
    [Test]
    public async Task A_change_that_is_written_names_nothing()
    {
        var written = Created([Created([], Rooms("Int"))], Rooms("Long"));

        await Assert.That(written).DoesNotContain("postgres:");
        await Assert.That(written).DoesNotContain("declare {");
    }

    private static string Rooms(string code) =>
        "module app; "
        + $"entity Room {{ tenant_id: Uuid; id: Uuid; code: {code}; "
        + "rules { primary(tenant_id, id); unique(tenant_id, code) } } "
        + "entity Visit { tenant_id: Uuid; id: Uuid; room: Room by (tenant_id shared, code); "
        + "rules { primary(tenant_id, id); unique(tenant_id, room.code) } } "
        + "entity Note { tenant_id: Uuid; id: Uuid; visit: Visit by (tenant_id shared, room.code); "
        + "rules { primary(tenant_id, id) } }";

    private static string Halls(string code) =>
        "module app; "
        + $"entity Hall {{ code: {code} @primary; tags: Set<String>(table: \"hall_tag\") }} "
        + "entity Seat { hall: Hall; number: Int; rules { primary(hall, number) } } "
        + "entity Ticket { id: Int @primary; seat: Seat }";

    private static string Coded(string declaration) =>
        "module app; "
        + declaration
        + "; "
        + "entity Room { id: Int @primary; code: Code @unique; previous: Code? } "
        + "entity Badge { id: Int @primary; code: Code } "
        + "entity Visit { id: Int @primary; room: Room by (code) }";

    // The lines of the comment over the 'declare' of the migration that takes the one schema to the other.
    private static string[] Named(string from, string to) =>
        [
            .. Created([Created([], from)], to)
                .Split('\n')
                .Where(x => x.StartsWith("#   ", System.StringComparison.Ordinal))
                .Select(x => x[4..]),
        ];
}
