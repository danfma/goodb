namespace Goodb.SourceGeneration.Schema;

/// <summary>The value types that the column of a migration may be altered to (specs/031, "Members").</summary>
internal static class TypeWidening
{
    public static bool Allows(string from, string to) =>
        from == to
        || (from, to)
            is
                ("Byte", "Short" or "Int" or "Long")
                or
                ("Short", "Int" or "Long")
                or
                ("Int", "Long" or "Decimal")
                or
                ("Long", "Decimal")
                or
                ("Float", "Double")
                or
                ("Char", "String");
}
