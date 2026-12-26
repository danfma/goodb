namespace Goodb.SourceGeneration.Schema;

/// <summary>Which type of value a member holds.</summary>
internal static class ValueFit
{
    // The member's own type, or a narrower number of the same family, which loses nothing on either database.
    public static bool Holds(string memberType, string valueType) =>
        memberType == valueType
        || (memberType, valueType)
            is
                ("Short", "Byte")
                or
                ("Int", "Byte" or "Short")
                or
                ("Long", "Byte" or "Short" or "Int")
                or
                ("Double", "Float");
}
