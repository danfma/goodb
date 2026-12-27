using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 066: <c>@length(min, max)</c> on both databases, and the migrations to and from it.</summary>
public sealed class LengthBoundsConformanceTests
{
    private const string Two = """
        module moved;

        entity Item {
          id: Int @primary;
          code: String @min_length(2) @max_length(3);
        }
        """;

    private const string One = """
        module moved;

        entity Item {
          id: Int @primary;
          code: String @length(2, 3, name: "item_code_size");
        }
        """;

    [Test]
    public async Task Characters_of_a_text_are_held_to_both_bounds()
    {
        using var project = new AuthoredProject();
        project.Create(One);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        // Two characters of four bytes and of two bytes each: characters are counted.
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'é😀')");
        await databases.TakesAsync("INSERT INTO ITEM VALUES (2, 'abc')");
        await databases.RefusesAsync("item_code_size", "INSERT INTO ITEM VALUES (3, 'é')");
        await databases.RefusesAsync("item_code_size", "INSERT INTO ITEM VALUES (4, 'abcd')");
    }

    [Test]
    public async Task Bytes_are_held_to_both_bounds()
    {
        using var project = new AuthoredProject();

        project.Create(
            """
            module moved;

            entity Item {
              id: Int @primary;
              code: Bytes @length(2, 3, name: "item_code_size");
            }
            """
        );

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        foreach (var (hex, isTaken) in new[] { ("01", false), ("0102", true), ("01020304", false) })
        {
            var postgres = $"INSERT INTO moved.item VALUES ({hex.Length}, '\\x{hex}')";
            var sqlite = $"INSERT INTO \"moved.item\" VALUES ({hex.Length}, X'{hex}')";

            if (isTaken)
            {
                await databases.PostgreSql.ExecuteAsync(postgres);
                await databases.Sqlite.ExecuteAsync(sqlite);

                continue;
            }

            await Assert
                .That(async () => await databases.PostgreSql.ExecuteAsync(postgres))
                .Throws<Npgsql.PostgresException>()
                .And.HasMessageContaining("item_code_size");

            await Assert
                .That(async () => await databases.Sqlite.ExecuteAsync(sqlite))
                .Throws<Microsoft.Data.Sqlite.SqliteException>()
                .And.HasMessageContaining("item_code_size");
        }
    }

    [Test]
    public async Task Migrations_go_from_two_constraints_to_one_and_back()
    {
        using var project = new AuthoredProject();
        project.Create(Two);
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);
        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'abc')");

        var written = project.Create(One);

        await Assert.That(written).Contains("@length(2, 3, name: \"item_code_size\")");
        await Assert.That(project.Create(One)).IsEqualTo(string.Empty);

        await databases.ApplyAsync(project);
        await databases.RefusesAsync("item_code_size", "INSERT INTO ITEM VALUES (2, 'a')");
        await databases.RefusesAsync("item_code_size", "INSERT INTO ITEM VALUES (3, 'abcd')");

        written = project.Create(Two);

        await Assert.That(written).Contains("@min_length(2)");
        await Assert.That(written).Contains("@max_length(3)");
        await Assert.That(project.Create(Two)).IsEqualTo(string.Empty);

        await databases.ApplyAsync(project);
        await databases.RefusesAsync("item_code_minlen", "INSERT INTO ITEM VALUES (4, 'a')");
        await databases.RefusesAsync("item_code_maxlen", "INSERT INTO ITEM VALUES (5, 'abcd')");
        await databases.TakesAsync("INSERT INTO ITEM VALUES (6, 'ab')");
    }

    [Test]
    public async Task A_wider_length_is_a_change_that_cannot_fail()
    {
        using var project = new AuthoredProject();
        project.Create(One);

        var wider = project.Create(One.Replace("@length(2, 3", "@length(1, 9"));

        await Assert.That(wider).Contains("@length(1, 9");
        await Assert.That(wider).DoesNotContain("may not satisfy");

        await Assert.That(project.Directory(PostgreSqlMigrationDatabase.Instance)).IsNotNull();
        await Assert.That(project.Directory(SqliteMigrationDatabase.Instance)).IsNotNull();
    }
}
