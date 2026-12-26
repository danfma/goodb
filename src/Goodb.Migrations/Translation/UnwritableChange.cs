namespace Goodb.Migrations.Translation;

/// <summary>The changes of a table for which no database is given SQL, whatever it could run: they are declared.</summary>
internal static class UnwritableChange
{
    /// <summary>Why the primary key of a table has no SQL, or null when it stays.</summary>
    public static string? OfTheKey(PhysicalTable before, PhysicalTable after, MemberOrigins origins)
    {
        var keyWas = after.KeyMembers.Select(x => origins.Before(new(after.Id, x)) ?? "");

        return keyWas.SequenceEqual(before.KeyMembers)
            ? null
            : $"the primary key of \"{after.Table.Name}\" changes; write it with 'declare'";
    }

    /// <summary>Why a column that a table gains has no SQL, or null.</summary>
    public static string? OfANewColumn(PhysicalColumn column) =>
        column.Definition.PrimaryKey || column.Definition.IsGenerated
            ? $"'{column.Member}' is a key or is numbered by the database; write it with 'declare'"
            : null;
}
