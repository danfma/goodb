using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

// The translation says what a schema is; what a database keeps of it, and how it takes a change, is the database's.
public sealed class TranslationPortTests
{
    private const string TwiceUnique =
        "create module m;\ncreate @unique(code, name: \"one\") @unique(code, name: \"two\") entity E "
        + "{ id: Int @primary; code: Int; }\n";

    [Test]
    public async Task A_table_has_every_constraint_it_is_declared_with()
    {
        var table = Tables(TwiceUnique).Single();

        await Assert.That(Uniques(table.Constraints)).IsEquivalentTo(["one", "two"]);
    }

    [Test]
    public async Task PostgreSql_keeps_one_of_two_uniques_over_the_same_columns()
    {
        var table = Tables(TwiceUnique).Single();

        await Assert
            .That(Uniques(PostgreSqlTranslation.Instance.ConstraintsKept(table)))
            .IsEquivalentTo(["one"]);
    }

    [Test]
    public async Task Each_unit_of_a_translation_has_the_tables_before_it_and_after_it()
    {
        var migrations = new[]
        {
            Parsed(1, "create module m;\ncreate entity E { id: Int @primary; }\n"),
            Parsed(2, "alter entity m.E { add a: Int?; }\nsql { SELECT 1 }\n"),
        };

        var translated = MigrationTranslation.Of(
            migrations,
            MigrationReplay.Run(migrations, NamingConvention.SnakeCase),
            NamingConvention.SnakeCase,
            PostgreSqlTranslation.Instance
        );

        var (added, sql) = (translated[1].Units[0], translated[1].Units[1]);

        await Assert.That(Columns(added.Before)).IsEqualTo("id");
        await Assert.That(Columns(added.After)).IsEqualTo("id, a");
        await Assert.That(Columns(sql.Before)).IsEqualTo("id, a");
        await Assert.That(Columns(sql.After)).IsEqualTo("id, a");
        await Assert.That(translated[1].Changes.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("alter entity E { drop b; }", "sql { SELECT 1 }")]
    [Arguments("alter entity E { add c: Int?; }", "sql { SELECT 1 }")]
    [Arguments("alter entity E { add c: Int?; }", "")]
    public async Task Across_a_declare_each_unit_starts_where_the_one_before_it_ended(
        string declared,
        string run
    )
    {
        var migrations = new[]
        {
            Parsed(1, "create module m;\ncreate entity E { id: Int @primary; b: Int?; }\n"),
            Parsed(
                2,
                $"module m;\nalter entity E {{ add a: Int?; }}\ndeclare {{ {declared} }} run {{ {run} }}\n"
                    + "alter entity E { add d: Int?; }\n"
            ),
        };

        var translated = MigrationTranslation.Of(
            migrations,
            MigrationReplay.Run(migrations, NamingConvention.SnakeCase),
            NamingConvention.SnakeCase,
            PostgreSqlTranslation.Instance
        );

        var units = translated[1].Units;

        await Assert
            .That(units.Skip(1).Select(x => Columns(x.Before)))
            .IsEquivalentTo(
                units.SkipLast(1).Select(x => Columns(x.After)),
                CollectionOrdering.Matching
            );
    }

    private static string Columns(System.Collections.Generic.IReadOnlyList<PhysicalTable> tables) =>
        string.Join(", ", tables.Single().Columns.Select(x => x.Definition.Name));

    private static string[] Uniques(
        System.Collections.Generic.IReadOnlyList<ConstraintDef> constraints
    ) => [.. constraints.Where(x => x.Kind == ConstraintIrKind.Unique).Select(x => x.Name)];

    private static System.Collections.Generic.IReadOnlyList<PhysicalTable> Tables(string migration)
    {
        var replay = MigrationReplay.Run([Parsed(1, migration)], NamingConvention.SnakeCase);

        return PhysicalLowering.TablesOf(replay.Final, [], NamingConvention.SnakeCase);
    }

    private static MigrationFile Parsed(int number, string text) =>
        MigrationParser.Parse($"migrations/{number:D4}_m{number}.goml", text);
}
