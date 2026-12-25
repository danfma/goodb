using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, piece G: from a table drawn at random to another, through the changes that a naive comparison gives, the
/// catalog is that of the second created at once, and every row is there with its values.
/// </summary>
public sealed class RandomChangeConformanceTests
{
    private const int Rows = 4;
    private const int EmptyRow = 3;

    public static IEnumerable<int> Seeds() => Enumerable.Range(1, 150);

    [Test]
    [MethodDataSource(nameof(Seeds))]
    public async Task The_changes_give_the_target_table_and_keep_the_rows(int seed)
    {
        var random = new Random(seed);
        var from = RandomTable.Draw(random);
        var to = from.Change(random);
        var before = LoweredSchema.Of(from.Schema);
        var after = LoweredSchema.Of(to.Schema);
        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO app.other VALUES (1), (2), (3), (4)");

        foreach (var row in Enumerable.Range(1, Rows))
        {
            var names = from.Members.Select(x => Column(before, x));

            var values = from.Members.Select(x =>
                x.IsOptional && row == EmptyRow ? "NULL" : x.Value(row)
            );

            await database.ExecuteAsync(
                $"INSERT INTO app.item ({string.Join(", ", names.Prepend("id").Prepend("extra"))}) "
                    + $"VALUES ({string.Join(", ", values.Prepend($"{row}").Prepend($"{row}"))})"
            );
        }

        var survivors = to.Members.Where(x => from.Members.Any(y => y.Name == x.Name)).ToList();

        var expected = await database.RowsAsync(
            Select(
                "app.item",
                survivors.Select(x =>
                    x.IsOptional
                        ? Column(before, from.Members.Single(y => y.Name == x.Name))
                        : $"coalesce({Column(before, from.Members.Single(y => y.Name == x.Name))}, {x.Fill})"
                )
            )
        );

        var changes = NaiveComparison.Changes(
            before.Entity("Item"),
            after.Entity("Item"),
            member => to.Members.Single(x => x.Name == member).Fill
        );

        await database.RunAsync([.. changes]);

        await database.ShouldBeAsync(after);

        var actual = await database.RowsAsync(
            Select($"app.{after.Table("Item").Name}", survivors.Select(x => Column(after, x)))
        );

        await Assert
            .That(string.Join('\n', actual))
            .IsEqualTo(string.Join('\n', expected))
            .Because($"{from.Schema} => {to.Schema}");
    }

    private static string Select(string table, IEnumerable<string> columns) =>
        $"SELECT {string.Join(", ", columns.Prepend("id"))} FROM {table} ORDER BY id";

    private static string Column(LoweredSchema schema, RandomMember member) =>
        schema.Entity("Item").Columns.Single(x => x.Member == member.Name).Name;
}
