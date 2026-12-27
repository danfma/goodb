namespace Goodb.Migrations.Translation;

/// <summary>What keeps the rows of tables apart (041): their policies and session defaults.</summary>
internal static class DeclaredGuards
{
    /// <summary>
    /// Whether a table that stays or is new is to have other policies or session defaults than it had, which only
    /// statements of Goodb's own write. All that a policy says counts: its name, where it holds and its condition; and
    /// so does the column that a session default fills.
    /// </summary>
    public static bool ChangesGuards(
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var were = before.ToDictionary(x => x.Id, x => GuardsOf(x).ToList());

        return after.Any(x =>
            !GuardsOf(x).SequenceEqual(were.TryGetValue(x.Id, out var had) ? had : [])
        );
    }

    private static IEnumerable<object> GuardsOf(PhysicalTable table)
    {
        foreach (var policy in table.Declared.Policies)
        {
            yield return policy;
        }

        foreach (var column in table.Columns)
        {
            if (column.Definition.SessionDefault is { } value)
            {
                yield return (column.Definition.Name, value);
            }
        }
    }
}
