using System;
using System.Linq;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>
/// 099: a view is followed by its name, which has the module in front of it, and the name of a module may start as that of
/// another one does.
/// </summary>
public sealed class RenamedModuleOfViewsTests
{
    private const string Modules = """
        create module sales
        create entity Shop { id: Int @primary }
        create module sales_archive @schema("archive")
        create entity Sale { id: Int @primary; amount: Int }
        create view Large {
          from s in Sale
          where s.amount > 100
          select { s.id }
        }
        """;

    [Test]
    public async Task A_view_of_another_module_whose_name_starts_alike_stays()
    {
        var statements = StatementsOfTheLast(Modules, "rename module sales to shop");

        await Assert.That(statements).DoesNotContain("VIEW");
    }

    [Test]
    public async Task A_view_of_the_module_is_followed()
    {
        // Its database schema stays, and with it the text of the view: one that was not followed would be made again.
        var statements = StatementsOfTheLast(Modules, "rename module sales_archive to past");

        await Assert.That(statements).DoesNotContain("VIEW");
    }

    private static string StatementsOfTheLast(params string[] texts)
    {
        var lines = texts.Select((x, i) => $"m{i + 1} {MigrationHash.Of(x).Value} 1\n");

        var files = texts
            .Select((x, i) => new MigrationDirectoryFile($"migrations/{i + 1:D4}_m{i + 1}.goml", x))
            .Append(
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    "goodb-migrations 1 naming=snake_case\n" + string.Concat(lines)
                )
            )
            .ToList();

        var reading = ReadableDirectory.From(files);

        var directory = reading.Directory is { } readable
            ? PreparedDirectory.Of(readable, PostgreSqlMigrationDatabase.Instance)
            : throw new InvalidOperationException(
                string.Join('\n', reading.Diagnostics.Select(x => x.Message))
            );

        var last = directory.InFileOrder.Migrations[^1];

        return last.Unwritable is null
            ? string.Join('\n', last.Statements.Select(x => x.Sql))
            : throw new InvalidOperationException(last.Unwritable.ToString());
    }
}
